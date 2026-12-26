using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LightSpace.Tests
{
    // Every child, including the unmodified CLI, receives an explicit desktop.
    // Only scratch files under the test directory are inherited as standard I/O.
    internal sealed class LegacyProcess
    {
        internal int ExitCode;
        internal string Output, Error;
        internal bool Stable;
        internal static readonly string Folder = AppDomain.CurrentDomain.BaseDirectory;

        private static void Require(bool value, string stage)
        {
            if (!value) throw new InvalidOperationException(stage);
        }

        internal static void AssertDesktop(string name)
        {
            int needed;
            var actual = new StringBuilder(128);
            Require(GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, actual, 256, out needed)
                && actual.ToString() == name, "test desktop binding failed");
            int input;
            Require(GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 6, out input, sizeof(int), out needed)
                && input == 0, "legacy test requires a non-input desktop");
        }

        internal static void Supervise()
        {
            string id = "LC_Legacy_" + Guid.NewGuid().ToString("N");
            IntPtr desktop = CreateDesktop(id, IntPtr.Zero, IntPtr.Zero, 0, 0x01FF, IntPtr.Zero);
            Require(desktop != IntPtr.Zero, "cannot create test desktop");
            LegacyProcess result;
            try
            {
                result = Run(id, typeof(LegacyProcess).Assembly.Location, "--fixture " + id, "", true);
            }
            finally { Require(CloseDesktop(desktop), "desktop close failed"); }

            Console.Write(result.Output);
            if (result.Error.Length > 0) Console.Error.Write(result.Error);
            bool gone = false;
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 2000)
            {
                IntPtr left = OpenDesktop(id, 0, false, 0x0040);
                int error = Marshal.GetLastWin32Error();
                if (left == IntPtr.Zero && error == 2) { gone = true; break; }
                if (left != IntPtr.Zero) CloseDesktop(left);
                System.Threading.Thread.Sleep(20);
            }
            Require(gone, "isolated desktop cleanup inconclusive");
            Console.WriteLine("PASS private desktop gone");
            Require(result.Stable, "foreground changed or unavailable, inconclusive");
            Console.WriteLine("PASS foreground handle samples unchanged");
            Require(result.ExitCode == 0, "legacy fixture did not pass");
        }

        internal static LegacyProcess Cli(string desktop, string args, string input)
        {
            return Run(desktop, Path.Combine(Folder, "LightCapture.Cli.exe"), args, input, false);
        }

        private static LegacyProcess Run(string desktop, string exe, string args, string input, bool supervise)
        {
            string root = Path.Combine(Folder, supervise ? "fixture" : "cli");
            string stdin = root + ".in", stdout = root + ".out", stderr = root + ".err";
            try
            {
                var result = new LegacyProcess();
                using (var source = new FileStream(stdin, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                using (var output = new FileStream(stdout, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var error = new FileStream(stderr, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var bytes = new UTF8Encoding(false).GetBytes(input);
                    source.Write(bytes, 0, bytes.Length);
                    source.Flush();
                    source.Position = 0;
                    IntPtr[] streams = { source.SafeFileHandle.DangerousGetHandle(),
                        output.SafeFileHandle.DangerousGetHandle(), error.SafeFileHandle.DangerousGetHandle() };
                    result.Execute(desktop, exe, args, streams, supervise);
                    GC.KeepAlive(source);
                    GC.KeepAlive(output);
                    GC.KeepAlive(error);
                }
                result.Output = File.ReadAllText(stdout, Encoding.UTF8);
                result.Error = File.ReadAllText(stderr, Encoding.UTF8);
                return result;
            }
            finally { File.Delete(stdin); File.Delete(stdout); File.Delete(stderr); }
        }

        private void Execute(string desktop, string exe, string args, IntPtr[] streams, bool supervise)
        {
            IntPtr job = CreateJobObject(IntPtr.Zero, null);
            Require(job != IntPtr.Zero, "job creation failed");
            var child = new ProcessInfo();
            var info = new StartupEx();
            IntPtr list = IntPtr.Zero, handles = IntPtr.Zero;
            IntPtr foreground = supervise ? GetForegroundWindow() : IntPtr.Zero;
            Stable = foreground != IntPtr.Zero;
            try
            {
                var limits = new Limits();
                limits.Flags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                Require(SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(limits)), "job setup failed");
                info.Startup.Size = Marshal.SizeOf(info);
                info.Startup.Desktop = @"WinSta0\" + desktop;
                info.Startup.Flags = 0x100;
                info.Startup.Input = streams[0];
                info.Startup.Output = streams[1];
                info.Startup.Error = streams[2];
                IntPtr size = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref size);
                Require(size != IntPtr.Zero, "invalid attribute list size");
                list = Marshal.AllocHGlobal(size);
                Require(InitializeProcThreadAttributeList(list, 2, 0, ref size), "attribute list unavailable");
                info.Attributes = list;
                handles = Marshal.AllocHGlobal(4 * IntPtr.Size);
                for (int i = 0; i < streams.Length; i++)
                {
                    Require(SetHandleInformation(streams[i], 1, 1), "test pipe setup failed");
                    Marshal.WriteIntPtr(handles, i * IntPtr.Size, streams[i]);
                }
                Marshal.WriteIntPtr(handles, 3 * IntPtr.Size, job);
                Require(UpdateProcThreadAttribute(list, 0, new IntPtr(0x20002), handles, new IntPtr(3 * IntPtr.Size),
                    IntPtr.Zero, IntPtr.Zero), "handle list failed");
                Require(UpdateProcThreadAttribute(list, 0, new IntPtr(0x2000D), IntPtr.Add(handles, 3 * IntPtr.Size),
                    new IntPtr(IntPtr.Size), IntPtr.Zero, IntPtr.Zero), "job list failed");
                var command = new StringBuilder("\"" + exe + "\" " + args);
                Require(CreateProcess(exe, command, IntPtr.Zero, IntPtr.Zero, true, 0x08080000,
                    IntPtr.Zero, Folder, ref info, out child), "isolated process startup failed");
                var timer = Stopwatch.StartNew();
                for (;;)
                {
                    uint wait = WaitForSingleObject(child.Process, 10);
                    if (supervise) Stable &= foreground == GetForegroundWindow();
                    if (wait == 0) break;
                    Require(wait == 258 && timer.ElapsedMilliseconds < (supervise ? 65000 : 9000),
                        "test process timed out");
                }
                Require(GetExitCodeProcess(child.Process, out ExitCode), "missing process status");
            }
            finally
            {
                CloseHandle(job);
                if (child.Process != IntPtr.Zero)
                {
                    WaitForSingleObject(child.Process, 1500);
                    CloseHandle(child.Process);
                    CloseHandle(child.Thread);
                }
                if (info.Attributes != IntPtr.Zero) DeleteProcThreadAttributeList(list);
                if (list != IntPtr.Zero) Marshal.FreeHGlobal(list);
                if (handles != IntPtr.Zero) Marshal.FreeHGlobal(handles);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Limits
        {
            internal long ProcessTime, JobTime;
            internal uint Flags;
            internal UIntPtr Minimum, Maximum;
            internal uint Limit;
            internal UIntPtr Affinity;
            internal uint Priority, Scheduling;
            internal ulong Reads, Writes, Other, BytesRead, BytesWritten, BytesOther;
            internal UIntPtr ProcessSize, JobSize, ProcessPeak, JobPeak;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StartupInfo
        {
            internal int Size;
            internal string Reserved, Desktop, Title;
            internal uint X, Y, Width, Height, Columns, Rows, Fill, Flags;
            internal short Show, Extra;
            internal IntPtr ExtraData, Input, Output, Error;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct StartupEx { internal StartupInfo Startup; internal IntPtr Attributes; }
        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInfo { internal IntPtr Process, Thread; internal uint Pid, Tid; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateDesktop(string name, IntPtr dev, IntPtr mode, uint flags, uint access, IntPtr security);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenDesktop(string name, uint flags, bool inherit, uint access);
        [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint tid);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder value, int length, out int needed);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(IntPtr handle, int index, out int value, int length, out int needed);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(IntPtr job, int kind, ref Limits limits, int size);
        [DllImport("kernel32.dll")] private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
        [DllImport("kernel32.dll")] private static extern bool UpdateProcThreadAttribute(IntPtr list, int flags, IntPtr key, IntPtr value, IntPtr size, IntPtr previous, IntPtr returned);
        [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool CreateProcess(string file, StringBuilder command, IntPtr processInfo, IntPtr threadInfo, bool inherit, uint flags, IntPtr env, string directory, ref StartupEx info, out ProcessInfo child);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
        [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr process, out int result);
        [DllImport("kernel32.dll")] private static extern bool SetHandleInformation(IntPtr handle, int mask, int flags);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    }
}
