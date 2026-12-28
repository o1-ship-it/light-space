using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal static class RealSharedTests
    {
        [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr process, out int code);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

        private static void Check(bool ok, string context)
        {
            if (!ok) throw new InvalidOperationException("Shared window test: " + context);
        }

        private static WindowTarget FindWindow(uint pid)
        {
            WindowTarget found = null;
            Check(SpinWait.SpinUntil(delegate
            {
                try { found = WindowTarget.List((int)pid).FirstOrDefault(w => w.Title == "133Parsecs.com Astrophotography Calculator"); }
                catch (FrameException error)
                {
                    if (error.Code != FrameError.Unavailable) throw;
                    return false; // Empty test desktop before the first window appears.
                }
                return found != null;
            }, 6000), "test fixture missing");
            return found;
        }


        private static string Profile(string root)
        {
            Directory.CreateDirectory(root);
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            return "APPDATA=" + root + "\0LOCALAPPDATA=" + root + "\0PATH=" + Environment.SystemDirectory +
                "\0SystemRoot=" + windows + "\0TEMP=" + root + "\0TMP=" + root + "\0USERPROFILE=" + root +
                "\0windir=" + windows + "\0\0";
        }
        private static string log;
        private static void Log(string result) { File.AppendAllText(log, result + Environment.NewLine); }

        private static Map Row(Map page, string role, string caption)
        {
            return ((object[])page["controls"]).Cast<Map>().Single(r =>
                Equals(r["role"], role) && ((string)r["name"]).Contains(caption));
        }

        private static void Deny(Client client, string tool, object args, string expected)
        {
            var result = client.Raw(tool, args);
            var message = (string)((Map)((object[])result["content"])[0])["text"];
            Check(Equals(Wire.Field(result, "isError"), true) && message.StartsWith(expected + " "), tool + " " + expected);
        }

        private static void Exercise(WindowTarget one, WindowTarget two)
        {
            const string time = "Exposure Time", focal = "Max FL", error = "Max Permitted";
            string before = Snapshot(two);
            Check(before == Snapshot(one) && before.Contains("655"), "unexpected app defaults");
            using (var owner = new Coordinator())
            using (var server = new AccessServer(owner))
            using (var client = new Client())
            {
                var pending = client.Tool("request_access", new { mode = "window", purpose = "查看一张计算器画面", prepare = true, execution_mode="shared_window",
                    require_agent = false, duration_minutes = 3, permissions = new[] { "view" } });
                Check(owner.State().Space == null && !owner.State().Approved, "early exposure");
                owner.Start(new Options { Kind = SpaceKind.Window, Target = one, AllowWindowControls = false, Minutes = 3 },
                    (string)pending["code"]);
                var status = client.Tool("get_workspace_status", new { mode = "window", wait_seconds = 1 });
                Check(Equals(status["executionIdentity"], "current_user") && Equals(status["executionMode"],"shared_window"), "wrong identity");
                string id = (string)status["workspace_id"];
                var inspect = new { workspace_id = id, offset = 0 };
                Deny(client, "inspect_controls", inspect, "not_granted");
                var windows=(object[])client.Tool("list_windows", new {workspace_id=id})["windows"];
                Check(windows.Length==1, "more than selected window");
                var frame=client.Tool("capture_window", new {workspace_id=id,window_id=((Map)windows[0])["window_id"]});
                Check(((byte[])frame["png"]).Length>128 && owner.State().Rights==Rights.None, "one frame");
                var upgrade=client.Tool("request_access", new {workspace_id=id,mode="window",
                    purpose="读取天文参数",execution_mode="shared_window",require_agent=false,duration_minutes=3,permissions=new[]{"read"}});
                Check(owner.State().Changing && !owner.State().Approved, "expected decision");
                owner.Authorize((string)upgrade["code"], Rights.Read, false, 3, true);
                Check(owner.State().Space.Id==id && owner.State().Rights==Rights.Read, "new task or wider scope");
                Log("PASS consumed single frame, separate simulated read approval on original window");
                Func<Map> read = () => client.Tool("inspect_controls", inspect);
                var first = read();
                var edit = new { workspace_id = id, control_id = Row(first, "text", focal)["control_id"], value = "500" };
                var select = new { workspace_id = id, control_id = Row(first, "option", time)["control_id"] };
                Deny(client, "set_control_text", edit, "not_granted");
                Deny(client, "invoke_control", select, "not_granted");
                var change = new { workspace_id = id, mode = "window", purpose = "计算曝光与反算焦距",
                    permissions = new[] { "read", "interact" }, duration_minutes = 3, require_agent = false };
                var addition = client.Tool("request_access", change);
                Deny(client, "set_control_text", edit, "awaiting_approval");
                owner.DeclineChange((string)addition["code"]);
                Deny(client, "set_control_text", edit, "not_granted");
                Check(Snapshot(one) == before, "changed after denial");
                Log("PASS simulated read only, pending, denial, application unchanged");
                // Separate simulated decision to amend the original task after denial.
                var next = client.Tool("request_access", change);
                Check(!Equals(next["code"], addition["code"]), "reused challenge");
                owner.Authorize((string)next["code"], Rights.Read | Rights.Interact, false);
                Check(owner.State().Space.Id == id, "task changed");
                Deny(client, "invoke_control", select, "inspect_required");
                Action<string, string> fill = (label, value) =>
                {
                    var row = Row(read(), "text", label);
                    client.Tool("set_control_text", new { workspace_id = id, control_id = row["control_id"], value });
                    Check(Equals(Row(read(), "text", label)["value"], value), "edit " + label);
                };
                Action<string, string> invoke = (kind, label) =>
                {
                    var row = Row(read(), kind, label);
                    client.Tool("invoke_control", new { workspace_id = id, control_id = row["control_id"] });
                    if (kind == "option") Check(Equals(Row(read(), kind, label)["value"], "已选中"), "select " + label);
                };
                var option = new { workspace_id = id, control_id = Row(read(), "option", time)["control_id"] };
                owner.Pause(true);
                owner.Pause(false);
                Deny(client, "invoke_control", option, "inspect_required");
                option = new { workspace_id = id, control_id = Row(read(), "option", time)["control_id"] };
                read();
                Deny(client, "invoke_control", option, "stale");
                Check(Snapshot(one) == before, "stale selection delivered");
                fill(error, "12");
                fill("Target Declination", "60");
                fill(focal, "500");
                fill("Max Field Rotation", "16");
                fill("Guide Star", "2");
                invoke("option", time);
                invoke("button", "Caclulate"); // spelling in the upstream UI
                // 45000 * 16 * cos(60 degrees) / (12 * 500 * 2) = 30 minutes.
                // The selected result is disabled. Change solve-for to read it
                // over the connector, never relax the disabled-control filter.
                Check(Snapshot(one).Contains("!" + 30.0.ToString("F1") + "|"), "exposure was not 30.0");
                invoke("option", focal);
                Check(Equals(Row(read(), "text", time)["value"], 30.0.ToString("F1")), "exposure readback");
                fill(time, "20");
                invoke("button", "Caclulate");
                Check(Snapshot(one).Contains("!" + 750.0.ToString("F1") + "|"), "inverse result was not 750.0");
                invoke("option", time);
                var final = read();
                Check(Equals(Row(final, "text", focal)["value"], 750.0.ToString("F1")), "inverse readback");
                Log("PASS real calculator via stdio, exposure = 30 min, inverse focal length at 20 min = 750 mm");
                string done = Snapshot(one);
                var replay = new { workspace_id = id, control_id = Row(final, "option", focal)["control_id"] };
                client.Tool("revoke_permission", new { workspace_id = id, permission = "read" });
                Check((owner.State().Rights & (Rights.Read | Rights.Interact)) == 0, "interaction survived revocation");
                Deny(client, "invoke_control", replay, "not_granted");
                var retry=client.Tool("request_access",new {workspace_id=id,mode="window",purpose="只读检查",
                    permissions=new[]{"read"},duration_minutes=2,require_agent=false});
                Check(owner.State().Changing,"not pending");
                var receipt=client.Tool("revoke_permission",new{workspace_id=id,permission="all"});
                Check(Equals(receipt["revoked"],"all") && owner.State().Code==null,"stdio release while pending");
                try {owner.Authorize((string)retry["code"],Rights.Read,false); throw new Exception("post-release approval");}
                catch(InvalidOperationException){}
                owner.Stop("结束测试共享");
                Check(one.HasSameOwner() && two.HasSameOwner(), "stopping terminated a pre-existing app");
                Check(done == Snapshot(one) && before == Snapshot(two), "window changed out of scope");
                Log("PASS revoked, replay blocked, both processes alive, same-title second app unchanged");
            }
        }

        // Independent verification only. Read the edit values of these two
        // controlled calculator PIDs, including disabled result fields.
        private delegate bool Visit(IntPtr h, IntPtr unused);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr root, Visit callback, IntPtr unused);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder name, int len);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(
            IntPtr window, int message, IntPtr w, StringBuilder l, int flags, int ms, out IntPtr result);

        private static string Snapshot(WindowTarget target)
        {
            Check(target.HasSameOwner(), "unexpected target");
            var values = new StringBuilder();
            bool valid = true;
            EnumChildWindows(target.Handle, delegate(IntPtr child, IntPtr unused)
            {
                uint pid;
                if (DesktopNative.GetWindowThreadProcessId(child, out pid) != target.ThreadId || pid != target.Pid)
                    return valid = false;
                var text = new StringBuilder(512);
                GetClassName(child, text, text.Capacity);
                if (!text.ToString().StartsWith("WindowsForms10.EDIT.", StringComparison.OrdinalIgnoreCase)) return true;
                text.Clear();
                IntPtr ignored;
                if (SendMessageTimeout(child, 13, new IntPtr(text.Capacity), text, 0x23, 250, out ignored) == IntPtr.Zero)
                    return valid = false;
                values.Append(IsWindowEnabled(child) ? "+" : "!").Append(text).Append('|');
                return true;
            }, IntPtr.Zero);
            Check(valid, "independent readback");
            return values.ToString();
        }

        // Test-only dependency. Pin the unmodified GUI sources, not a supplied
        // binary. 133Parsecs/PolarAlignmentCalculator (GPLv3), commit
        // 506131800d6b5f4e0e2981aafda737717881b294, directory ApCalculator.GUI.
        private static string BuildApp(string folder)
        {
            string source = Environment.GetEnvironmentVariable("LIGHTSPACE_TEST_POLAR_SOURCES");
            Check(!String.IsNullOrEmpty(source) && Path.IsPathRooted(source), "set LIGHTSPACE_TEST_POLAR_SOURCES");
            Func<string, string, string> load = (file, digest) =>
            {
                byte[] bytes = File.ReadAllBytes(Path.Combine(source, file));
                using (var hash = System.Security.Cryptography.SHA256.Create())
                    Check(BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "") == digest, "source mismatch " + file);
                return Encoding.UTF8.GetString(bytes).TrimStart('\ufeff');
            };
            string[] sources = {
                load("Program.cs", "814B15078AAFFA55053BDF396A7B0E7CDC57B636482827401B1C8B51E2E66A7B"),
                load("Form1.cs", "12F4AE3871563E0899DC2FC0F060D4D3E930FE04F4624DA6CEAEE161D9170BCC"),
                load("Form1.Designer.cs", "6ED6108A7EA19B0718D6EEAC8D79C6464780811539031160B6AD0CA1DABFD25E")
            };
            Check(!Directory.Exists(folder), "test directory must be new");
            Directory.CreateDirectory(folder);
            var settings = new System.CodeDom.Compiler.CompilerParameters
            {
                GenerateExecutable = true, OutputAssembly = Path.Combine(folder, "ApCalculator.GUI.exe"),
                CompilerOptions = "/platform:x64 /target:winexe /optimize+",
                TempFiles = new System.CodeDom.Compiler.TempFileCollection(folder)
            };
            settings.ReferencedAssemblies.AddRange(new[] { "System.dll", "System.Core.dll", "System.Data.dll",
                "System.Windows.Forms.dll", "System.Drawing.dll" });
            using (var provider = new Microsoft.CSharp.CSharpCodeProvider())
                Check(!provider.CompileAssemblyFromSource(settings, sources).Errors.HasErrors, "calculator compilation");
            return settings.OutputAssembly;
        }

        private static int OnTestDesktop(string name)
        {
            DesktopNative.VerifyDesktop(name);
            string root = AppDomain.CurrentDomain.BaseDirectory;
            string path = BuildApp(Path.Combine(root, name));
            log = Path.Combine(root, name + ".log");
            string desktop = DesktopNative.LocalDesktopPath(name);
            using (var job = DesktopNative.NewJob())
            {
                var a = DesktopNative.LaunchChild(job, path, "", desktop, Path.GetDirectoryName(path), Profile(Path.Combine(root, name, "a")));
                try
                {
                    WindowTarget one = FindWindow(a.pid);
                    var b = DesktopNative.LaunchChild(job, path, "", desktop, Path.GetDirectoryName(path), Profile(Path.Combine(root, name, "b")));
                    try
                    {
                        WindowTarget two = FindWindow(b.pid);
                        Check(a.pid != b.pid && one.Handle != two.Handle && one.Title == two.Title, "fixture collision");
                        var timer = Stopwatch.StartNew();
                        int samples = 0, hits = 0;
                        using (var done = new ManualResetEvent(false))
                        {
                            var monitor = new Thread(delegate()
                            {
                                do
                                {
                                    uint pid;
                                    if (DesktopNative.GetWindowThreadProcessId(GetForegroundWindow(), out pid) != 0 &&
                                        (pid == a.pid || pid == b.pid)) hits++;
                                    samples++;
                                } while (!done.WaitOne(15));
                            }) { IsBackground = true };
                            monitor.Start();
                            try { Exercise(one, two); }
                            finally { done.Set(); monitor.Join(); }
                        }
                        Check(hits == 0, "test app in foreground");
                        Log("Elapsed ms = " + timer.ElapsedMilliseconds + ", sampled test foreground = " + hits + "/" + samples);
                    }
                    finally { DesktopNative.CloseHandle(b.process); }
                }
                finally { DesktopNative.CloseHandle(a.process); }
            }
            return 0;
        }

        internal static int Run(string[] args)
        {
            string root = AppDomain.CurrentDomain.BaseDirectory;
            Guid key;
            if (args.Length == 2 && Guid.TryParseExact(args[1], "N", out key))
            {
                string desktop = "LightSpace_" + key.ToString("N");
                DesktopNative.VerifyDesktop(desktop);
                try { return OnTestDesktop(desktop); }
                catch (Exception ex)
                {
                    File.AppendAllText(Path.Combine(root, desktop + ".log"), ex.ToString());
                    return 1;
                }
            }
            Check(args.Length == 1, "unexpected test arguments");
            key = Guid.NewGuid();
            string name = "LightSpace_" + key.ToString("N");
            IntPtr before = GetForegroundWindow();
            IntPtr desk = DesktopNative.CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x01ff, IntPtr.Zero);
            Check(desk != IntPtr.Zero, "test desktop");
            try
            {
                DesktopNative.EnsureNonInput(desk);
                using (var job = DesktopNative.NewJob(privateBrowser: true))
                {
                    var test = DesktopNative.LaunchChild(job, typeof(RealSharedTests).Assembly.Location, "--real-shared " + key.ToString("N"),
                        DesktopNative.LocalDesktopPath(name), root, null);
                    try
                    {
                        int code;
                        Check(DesktopNative.WaitForSingleObject(test.process, 30000) == 0, "timeout");
                        string log = Path.Combine(root, name + ".log");
                        if (File.Exists(log)) Console.WriteLine(File.ReadAllText(log));
                        Check(GetExitCodeProcess(test.process, out code) && code == 0, "test process");
                        DesktopNative.EnsureNonInput(desk);
                        Console.WriteLine("REAL COMPONENT / simulated approval. Foreground unchanged at endpoints = " + (before == GetForegroundWindow()));
                        return 0;
                    }
                    finally { DesktopNative.CloseHandle(test.process); }
                }
            }
            finally { DesktopNative.CloseDesktop(desk); }
        }
    }
}

