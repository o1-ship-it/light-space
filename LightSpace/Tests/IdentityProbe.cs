using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal static class IdentityProbe
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool QueryInformationJobObject(SafeFileHandle job, int info, IntPtr data, int size, out int returned);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeFileHandle OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(SafeFileHandle process, uint timeout);

        private static T Field<T>(object value, string name)
        {
            return (T)value.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(value);
        }

        private static int[] Members(AgentProcess worker)
        {
            const int size = 8 + 48 * 8;
            IntPtr memory = Marshal.AllocHGlobal(size);
            try
            {
                int used;
                if (!QueryInformationJobObject(Field<SafeFileHandle>(worker, "job"), 3, memory, size, out used))
                    throw new Win32Exception();
                int count = Marshal.ReadInt32(memory, 4);
                // The Lab controller can be alone while its child is still being
                // created. The parent checks the final set before permitting exit.
                if (count < 1 || count > 48 || count != Marshal.ReadInt32(memory))
                    throw new InvalidDataException("Incomplete job member list");
                return Enumerable.Range(0, count).Select(i => Marshal.ReadIntPtr(memory, 8 + i * IntPtr.Size).ToInt32()).ToArray();
            }
            finally { Marshal.FreeHGlobal(memory); }
        }

        private static bool Gone(int pid)
        {
            using (var handle = OpenProcess(0x100000, false, pid)) // SYNCHRONIZE, no process modification
            {
                if (handle.IsInvalid)
                {
                    // A retained kernel object can still return access denied for
                    // this other user's PID. Confirm absence from the running list
                    // for this exact child ID. Access denied alone never passes.
                    if (Marshal.GetLastWin32Error() == 87) return true;
                    try { using (Process.GetProcessById(pid)) return false; }
                    catch (ArgumentException) { return true; }
                }
                return WaitForSingleObject(handle, 0) == 0;
            }
        }

        private static int AbruptExitFixture(string mode)
        {
            if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
            bool files = mode == "files", browser = mode == "firefox", lab = mode == "lab", application = mode == "app";
            using (var watchdog = new Timer(delegate { Environment.Exit(10); }, null, 30000, Timeout.Infinite))
            using (var space = new Workspace(new Options { Program = application ? ApplicationChannel.Drawing : null,
                Kind = application ? SpaceKind.Application : lab ? SpaceKind.Lab : browser ? SpaceKind.Browser : files ? SpaceKind.Files : SpaceKind.Note,
                UseAgent = true, Engine = lab ? "python" : browser ? "firefox" : null, SampleFiles = files, AllowOutputs = files }))
            {
                if (files) space.WriteOutput("未导出.txt", "This generated text stays in memory.");
                else if (!lab) space.Capture();
                if (browser && (!space.IsAgent || space.Engine != "firefox" ||
                    !((string)space.Inspect(0)["text"]).Contains("城市书架"))) throw new InvalidOperationException();
                if (application)
                {
                    var button = ((object[])space.Inspect(0)["controls"]).Cast<Map>().Single(m=>Equals(m["name"],"打开详情 B"));
                    space.Act((string)button["control_id"],"invoke","");
                    if (!SpinWait.SpinUntil(()=>space.AppWindows().Any(w=>Equals(w["primary_process"],false)),5000))
                        throw new Exception("No companion window");
                }
                var channel = lab ? Field<AgentChannel>(space.Lab, "channel") :
                    browser || application ? Field<AgentChannel>(Field<RemoteSurface>(space, "live"), "channel") :
                    Field<AgentChannel>(Field<AgentTask>(space, "agent"), "channel");
                var station = Field<PrivateStation>(channel, "station");
                var worker = Field<AgentProcess>(channel, "worker");
                if (lab)
                {
                    // Only this probe's new temp root. Prove the actual Python
                    // child is alive with an open file before simulating a crash.
                    const string script = "import os,time\nf=open('held-%d.tmp'%os.getpid(),'xb')\nf.write(b'fixture')\nf.flush()\ntime.sleep(12)";
                    var running = System.Threading.Tasks.Task.Run(() =>
                        space.Lab.Run(new LabProgram(script, ""), false, CancellationToken.None));
                    string temp = Path.Combine(station.Folder.Home, "Temp");
                    bool active = SpinWait.SpinUntil(() => Directory.GetDirectories(temp, "job-*").Any(dir =>
                        Members(worker).Any(pid => File.Exists(Path.Combine(dir, "held-" + pid + ".tmp")))), 3500);
                    if (!active || running.IsCompleted) throw new InvalidOperationException("No active Lab child with open handle");
                }
                var ids = Members(worker).Concat(new[] { Field<Process>(station, "builder").Id });
                Console.WriteLine(Path.GetFileName(station.Folder.Root) + "|" + String.Join(",", ids));
                Console.Out.Flush();
                if (Console.In.ReadLine() == "terminate-this-fixture") Environment.Exit(42); // Skip Dispose on purpose.
                return 9;
            }
        }

        private static void Crash(string mode)
        {
            string exe = Assembly.GetExecutingAssembly().Location;
            using (var probe = Process.Start(new ProcessStartInfo(exe, "--abrupt-" + mode)
            {
                CreateNoWindow = true, UseShellExecute = false,
                RedirectStandardInput = true, RedirectStandardOutput = true
            }))
            {
                var info = probe.StandardOutput.ReadLineAsync();
                if (!info.Wait(20000) || info.Result == null) throw new TimeoutException("Missing isolated fixture");
                var parts = info.Result.Split('|');
                const string prefix = "LightSpace-Task-";
                Guid key;
                if (parts.Length != 2 || !parts[0].StartsWith(prefix, StringComparison.Ordinal) ||
                    !Guid.TryParseExact(parts[0].Substring(prefix.Length), "N", out key))
                    throw new InvalidDataException("Invalid fixture startup");
                var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    prefix + key.ToString("N"));
                var members = parts[1].Split(',').Select(Int32.Parse).ToArray();
                if (members.Length < (mode=="app" ? 4 : 3) || !Directory.Exists(path) || members.Any(pid => pid <= 0 || Gone(pid)))
                    throw new InvalidDataException("Fixture not active before abrupt exit");
                var elapsed = Stopwatch.StartNew();
                probe.StandardInput.WriteLine("terminate-this-fixture");
                probe.StandardInput.Flush();
                if (!probe.WaitForExit(8000) || probe.ExitCode != 42) throw new Exception("Fixture did not terminate as requested");
                while (elapsed.ElapsedMilliseconds < 12000 && (Directory.Exists(path) || !members.All(Gone))) Thread.Sleep(100);
                if (Directory.Exists(path) || !members.All(Gone))
                    throw new Exception("Crash recovery: residual processes=" + members.Count(pid => !Gone(pid)) +
                        ", residual directory=" + Directory.Exists(path));
                Console.WriteLine("PASS abrupt manager exit (" + mode + "): " +
                    members.Length + " task processes including station exited, task directory absent, " +
                    elapsed.ElapsedMilliseconds + " ms");
            }
        }

        private static int Main(string[] args)
        {
            try
            {
                foreach (var mode in new[] { "note", "files", "firefox", "lab", "app" })
                    if (args.Length == 1 && args[0] == "--abrupt-" + mode) return AbruptExitFixture(mode);
                if (args.Length > 0) return 2;
                Console.WriteLine("Probe: logon-specific noninteractive station");
                using (var deadline = new CancellationTokenSource(30000))
                using (var channel = new AgentChannel(deadline.Token))
                {
                    if (!channel.IsValid) throw new InvalidOperationException("Channel not ready");
                    bool locked = false;
                    try { using (AgentIdentity.OpenBinding(true)) { } }
                    catch (InvalidOperationException) { locked = true; }
                    if (!locked) throw new Exception("Active task permitted account maintenance");
                    Console.WriteLine("PASS real logon, standard token, non-input desktop, peer PID, job, generated deny/RO/RW, NTFS owner SID");
                    var result = channel.Call(new Map { { "op", "close" } }, deadline.Token);
                    if (!Equals(Wire.Field(result, "ok"), true)) throw new Exception("Close failed");
                }
                Console.WriteLine("PASS clean close");
                using (var lease = AgentIdentity.OpenBinding(true))
                    if (AgentIdentity.ReadBinding(lease, false).Sid == AgentIdentity.Operator) throw new InvalidDataException();
                Console.WriteLine("PASS maintenance blocked while active, exclusive read released after stop");
                Crash("app");
                Crash("note");
                Crash("files");
                if (LabSpec.Missing("python") == null) Crash("lab");
                try { if (File.Exists(FirefoxTransport.Installed)) Crash("firefox"); }
                catch (LiveFailure failure)
                {
                    if (failure.Code != "missing") throw;
                    Console.WriteLine("SKIP Firefox not installed");
                }
                return 0;
            }
            catch (Exception ex)
            {
                for (var e = ex; e != null; e = e.InnerException)
                {
                    var native = e as Win32Exception;
                    Console.WriteLine("{0} {1} {2}", e.GetType().Name, native != null ? native.NativeErrorCode : 0, e.Message);
                }
                return 1;
            }
        }
    }
}
