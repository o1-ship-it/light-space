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
        internal const string Demo = "sample", CharacterMap = "characters", FontSample = "font";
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
                case CharacterMap: return "Windows 字符映射表";
                case FontSample: return "Windows 字体查看器";
                default: return Path.GetFileName(target);
            }
        }

        private static bool Running(string path)
        {
            bool running = false;
            foreach (var proc in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path)))
                using (proc) { if (!proc.HasExited) running = true; }
            return running;
        }

        internal static string CheckProgram(string path)
        {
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
                if (input.BaseStream.Length < 256 || input.ReadUInt16() != 0x5a4d) throw new LiveFailure("unsupported");
                input.BaseStream.Position = 0x3c;
                int start = input.ReadInt32();
                if (start < 64 || start > input.BaseStream.Length - 128) throw new LiveFailure("unsupported");
                input.BaseStream.Position = start;
                if (input.ReadUInt32() != 0x4550) throw new LiveFailure("unsupported");
                input.BaseStream.Position = start + 22;
                if ((input.ReadUInt16() & 0x2000) != 0) throw new LiveFailure("unsupported");
                input.BaseStream.Position = start + 24 + 68;
                if (input.ReadUInt16() != 2) throw new LiveFailure("unsupported"); // Windows GUI subsystem
            }
            return path;
        }

        internal static string Name(Guid key) { return "LightSpace_App_" + key.ToString("N"); }
        internal static string Pipe(Guid key) { return "LightSpace.App." + key.ToString("N"); }

        [StructLayout(LayoutKind.Sequential)] private struct Attributes { internal int Size; internal IntPtr Descriptor; internal int Inherit; }
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, uint access, ref Attributes sa);

        private static IntPtr NewDesktop(string name, string sid)
        {
            // A new object only. No edit to the interactive station or any existing desktop.
            var descriptor = new RawSecurityDescriptor("D:P(A;;0x200C7;;;" + sid + ")");
            byte[] raw = new byte[descriptor.BinaryLength];
            descriptor.GetBinaryForm(raw, 0);
            var pinned = GCHandle.Alloc(raw, GCHandleType.Pinned);
            try
            {
                var security = new Attributes { Size = Marshal.SizeOf(typeof(Attributes)), Descriptor = pinned.AddrOfPinnedObject() };
                var handle = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x200C7, ref security);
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

        internal ApplicationChannel(string target, CancellationToken cancel)
        {
            string root = AppDomain.CurrentDomain.BaseDirectory;
            string worker = Path.Combine(root, Worker);
            string executable, args = "";
            Guid key = Guid.NewGuid();
            switch (target)
            {
                case Demo: executable = worker; args = "sample " + key.ToString("N"); break;
                case CharacterMap: executable = Path.Combine(Environment.SystemDirectory, "charmap.exe"); break;
                case FontSample:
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
                desk = NewDesktop(name, sid);
                DesktopNative.EnsureNonInput(desk);
                string path = DesktopNative.LocalDesktopPath(name);
                if (!path.StartsWith(@"WinSta0\", StringComparison.OrdinalIgnoreCase)) throw new LiveFailure("unsupported");
                pipe = LocalPipe.Listen(Pipe(key), "D:P(A;;GA;;;" + sid + ")");
                var connecting = Task.Factory.FromAsync(pipe.BeginWaitForConnection, pipe.EndWaitForConnection, null);
                job = DesktopNative.NewJob();
                string block = EnvironmentBlock();
                // Hold both chosen images against replacement while starting. Both
                // processes are enrolled atomically at creation. No third process.
                using (File.OpenRead(worker))
                using (File.OpenRead(executable))
                {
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
                    Wire.Write(pipe, "LightSpace.App/1", 64);
                }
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
                return DesktopNative.WaitForSingleObject(app, 0) == 258 && DesktopNative.WaitForSingleObject(helper, 0) == 258;
            }
        }

        private void Interrupt()
        {
            if (Interlocked.Exchange(ref interrupted, 1) != 0) return;
            try { if (job != null && !job.IsClosed) LiveCommon.TerminateJobObject(job, 1); }
            catch (ObjectDisposedException) { }
            if (pipe != null) pipe.Dispose();
        }

        internal Map Exchange(Map query, CancellationToken cancel)
        {
            lock (gate)
            {
                if (!Valid) throw new LiveFailure("window");
                cancel.ThrowIfCancellationRequested();
                try
                {
                    using (cancel.Register(Interrupt))
                    using (var timer = new Timer(delegate { Interrupt(); }, null, query == null ? 12000 : 6500, Timeout.Infinite))
                    {
                        if (query != null) Wire.Write(pipe, Wire.Encode(query), 65536);
                        return Wire.Decode(Wire.Read(pipe, Wire.MaxReply));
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
