using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // A local human chooses ONE trusted Win32 app. No shell, URL, arguments, protocol
    // handlers or pre-existing window adoption. Manager and MCP never join its desktop.
    internal sealed class ApplicationChannel : IDisposable
    {
        internal const string Demo = "sample", Drawing = "drawing", CharacterMap = "characters", FontSample = "font";
        internal const string Worker = "LightSpace.Application.exe";
        private readonly object gate = new object();
        private readonly NamedPipeServerStream pipe;
        private readonly SafeFileHandle job;
        private readonly IntPtr app, helper, desk;
        private int disposed, interrupted;

        internal static string Label(string target)
        {
            switch (target)
            {
                case Demo: return "便笺排版实验";
                case Drawing: return "图形工作台";
                case CharacterMap: return "Windows 字符映射表";
                case FontSample: return "Windows 字体查看器";
                default: return Path.GetFileName(target);
            }
        }

        internal static bool Running(string path)
        {
            bool running = false;
            foreach (var proc in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path)))
                using (proc) { running = true; }
            return running;
        }

        internal static string CheckProgram(string path)
        {
            ApplicationImage image;
            return CheckProgram(path, out image);
        }

        internal static string CheckProgram(string path, out ApplicationImage image, bool fingerprint=false)
        {
            image = null;
            if (String.IsNullOrWhiteSpace(path) || path.Length > 240 || path.Length < 7 ||
                path[1] != ':' || path[2] != '\\' || path.IndexOf(':', 2) >= 0 ||
                path.IndexOfAny(new[] { '"', '\0', '/', '\n', '\r' }) >= 0 ||
                !String.Equals(path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) ||
                !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                path.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                new DriveInfo(path.Substring(0, 3)).DriveType != DriveType.Fixed)
                throw new LiveFailure("unsupported");
            string stem = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            // Common shell, debugger, single-instance and Store launchers must not
            // redirect to the operator's desktop. This is not a security sandbox.
            if (stem.StartsWith("lightspace", StringComparison.Ordinal) ||
                new[] { "轻境", "轻境账户", "轻截图", "explorer", "chrome", "msedge", "firefox", "cmd", "powershell",
                    "pwsh", "rundll32", "regsvr32", "wscript", "cscript", "mshta", "mmc", "control",
                    "regedit", "taskmgr", "msiexec", "notepad", "calc", "mspaint", "wt", "iexplore", "conhost" }.Contains(stem))
                throw new LiveFailure("unsupported");
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new LiveFailure("unsupported");
            using (new AuthorizedFolder(Path.GetDirectoryName(path)))
            using (var input = new BinaryReader(File.OpenRead(path)))
            {
                image = ApplicationImage.Read(path,input);
                if (image.Refusal != null) throw new LiveFailure(image.Refusal);
                if (fingerprint)
                {
                    input.BaseStream.Position=0;
                    image.Fingerprint=ApplicationJob.Digest(input.BaseStream);
                    image.Widgets=WidgetRuntime.Detect(path,image);
                }
            }
            return path;
        }

        internal static string Name(Guid key) { return "LightSpace_App_" + key.ToString("N"); }
        internal static string Pipe(Guid key) { return "LightSpace.App." + key.ToString("N"); }

        [StructLayout(LayoutKind.Sequential)] private struct Attributes { internal int Size; internal IntPtr Descriptor; internal int Inherit; }
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, uint access, ref Attributes sa);

        private static IntPtr NewDesktop(string name, string sid, bool messages)
        {
            // A new object only. No edit to the interactive station or any existing desktop.
            // Opt-in toolkit message hooks on this fresh task desktop only.
            uint rights=0x200C7u | (messages ? 8u : 0u);
            var descriptor = new RawSecurityDescriptor("D:P(A;;0x"+rights.ToString("X")+";;;" + sid + ")");
            byte[] raw = new byte[descriptor.BinaryLength];
            descriptor.GetBinaryForm(raw, 0);
            var pinned = GCHandle.Alloc(raw, GCHandleType.Pinned);
            try
            {
                var security = new Attributes { Size = Marshal.SizeOf(typeof(Attributes)), Descriptor = pinned.AddrOfPinnedObject() };
                var handle = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, rights, ref security);
                if (handle == IntPtr.Zero) throw new Win32Exception();
                return handle;
            }
            finally { pinned.Free(); }
        }

        private static string EnvironmentBlock()
        {
            var pairs = new SortedDictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in new[] { "SystemRoot", "windir", "SystemDrive", "ProgramFiles", "ProgramFiles(x86)",
                "ProgramData", "ProgramW6432", "CommonProgramFiles", "CommonProgramFiles(x86)", "NUMBER_OF_PROCESSORS",
                "PROCESSOR_ARCHITECTURE", "TEMP", "TMP", "OS" })
            {
                string value = Environment.GetEnvironmentVariable(name);
                if (!String.IsNullOrEmpty(value)) pairs[name] = value;
            }
            pairs["PATH"] = Environment.SystemDirectory;
            var result = new StringBuilder();
            foreach (var pair in pairs) result.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
            return result.Append('\0').ToString();
        }

        internal ApplicationChannel(string target, bool canvas, CancellationToken cancel, bool messages=false)
        {
            string root = AppDomain.CurrentDomain.BaseDirectory;
            string worker = Path.Combine(root, Worker);
            string executable, args = "";
            Guid key = Guid.NewGuid();
            switch (target)
            {
                case Drawing: executable = worker; args = "drawing " + key.ToString("N"); break;
                case Demo: executable = worker; args = "sample " + key.ToString("N"); break;
                case CharacterMap: executable = Path.Combine(Environment.SystemDirectory, "charmap.exe"); break;
                case FontSample:
                    if (canvas) throw new LiveFailure("scope");
                    executable = Path.Combine(Environment.SystemDirectory, "fontview.exe");
                    string font = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Fonts\arial.ttf");
                    if (!File.Exists(font)) throw new LiveFailure("unsupported");
                    // FontView parses its entire command tail as a file name, including quotes.
                    if (font.IndexOfAny(new[] { '"', '\r', '\n' }) >= 0) throw new LiveFailure("unsupported");
                    args = font;
                    break;
                default: executable = CheckProgram(target); break;
            }
            if (executable != worker && Running(executable))
                throw new InvalidOperationException("检测到同名程序正在运行。为避免转交日常窗口，本次未启动。");
            if (!File.Exists(worker) || !File.Exists(executable)) throw new LiveFailure("unsupported");
            string sid;
            using (var user = WindowsIdentity.GetCurrent())
            {
                if (new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new InvalidOperationException("请用普通权限启动轻境。");
                sid = user.User.Value;
            }
            cancel.ThrowIfCancellationRequested();
            try
            {
                var name = Name(key);
                desk = NewDesktop(name, sid, messages);
                DesktopNative.EnsureNonInput(desk);
                string path = DesktopNative.LocalDesktopPath(name);
                if (!path.StartsWith(@"WinSta0\", StringComparison.OrdinalIgnoreCase)) throw new LiveFailure("unsupported");
                pipe = LocalPipe.Listen(Pipe(key), "D:P(A;;GA;;;" + sid + ")");
                var connecting = Task.Factory.FromAsync(pipe.BeginWaitForConnection, pipe.EndWaitForConnection, null);
                job = DesktopNative.NewJob(false,true);
                string block = EnvironmentBlock();
                // Hold both chosen images against replacement while starting. Both
                // processes join the same UI-restricted job atomically at creation.
                using (File.OpenRead(worker))
                using (File.OpenRead(executable))
                {
                    if (executable == target) CheckProgram(executable);
                    var program = DesktopNative.LaunchChild(job, executable, args, path, Path.GetDirectoryName(executable), block);
                    app = program.process;
                    var capture = DesktopNative.LaunchChild(job, worker,
                        "serve " + key.ToString("N") + " " + DesktopNative.GetCurrentProcessId() + " " + program.pid,
                        path, root, block);
                    helper = capture.process;
                    var elapsed = Stopwatch.StartNew();
                    while (!connecting.Wait(25))
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (!Valid || elapsed.ElapsedMilliseconds > 6500) throw new LiveFailure("window");
                    }
                    uint actual;
                    if (!DesktopNative.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out actual) || actual != capture.pid)
                        throw new LiveFailure("window");
                    Wire.Write(pipe, "LightSpace.App/2", 64);
                    Wire.Write(pipe, Wire.Encode(new { canvas, locked = target == FontSample }), 256);
                }
            }
            catch (Win32Exception ex)
            {
                Dispose();
                if (ex.NativeErrorCode == 740) throw new LiveFailure("elevation");
                throw;
            }
            catch { Dispose(); throw; }
        }

        internal bool Valid
        {
            get
            {
                if (Volatile.Read(ref disposed) != 0 || Volatile.Read(ref interrupted) != 0) return false;
                try { DesktopNative.EnsureNonInput(desk); }
                catch { return false; }
                return DesktopNative.WaitForSingleObject(helper, 0) == 258 && LiveCommon.HasMembers(job,1);
            }
        }

        private void Interrupt()
        {
            if (Interlocked.Exchange(ref interrupted, 1) != 0) return;
            try { if (job != null && !job.IsClosed) LiveCommon.TerminateJobObject(job, 1); }
            catch (ObjectDisposedException) { }
            if (pipe != null) pipe.Dispose();
        }

        internal Map Exchange(Map query, CancellationToken cancel,Func<bool> confirm)
        {
            lock (gate)
            {
                if (!Valid) throw new LiveFailure("window");
                cancel.ThrowIfCancellationRequested();
                try
                {
                    using (cancel.Register(Interrupt))
                    using (var timer = new Timer(delegate { Interrupt(); }, null, query == null ? 18000 : Equals(query["op"],"inspect") || Equals(query["op"],"overview") || Equals(query["op"],"key_targets") || confirm!=null ? 14000 : 6500, Timeout.Infinite))
                    {
                        if (query != null) Wire.Write(pipe, Wire.Encode(query), 65536);
                        return LiveServer.Reply(pipe,confirm,query!=null && Equals(query["op"],"overview"),
                            query!=null && Equals(query["op"],"gesture"));
                    }
                }
                catch
                {
                    bool timedOut = Volatile.Read(ref interrupted) != 0;
                    Interrupt();
                    cancel.ThrowIfCancellationRequested();
                    throw new LiveFailure(timedOut ? "timeout" : "window");
                }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            try { Interrupt(); LiveCommon.Stop(job); }
            finally
            {
                if (app != IntPtr.Zero) DesktopNative.CloseHandle(app);
                if (helper != IntPtr.Zero) DesktopNative.CloseHandle(helper);
                if (desk != IntPtr.Zero && !DesktopNative.CloseDesktop(desk)) throw new IOException("应用桌面清理未确认。");
            }
        }
    }
}
