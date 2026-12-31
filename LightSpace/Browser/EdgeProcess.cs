using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace LightSpace
{
    // Each browser gets a fresh profile, an inactive desktop, two inherited handles
    // and an unnamed kill-on-close job. No DevTools TCP listener is opened.
    internal sealed class EdgeProcess : IDisposable
    {
        internal AnonymousPipeServerStream Commands { get; private set; }
        internal AnonymousPipeServerStream Replies { get; private set; }

        private IntPtr job, desktop;
        private SafeFileHandle process;
        private readonly string folder;
        private int closed;
        private Exception cleanupFailure;
        private object cleanupGate;

        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeFileHandle value, uint milliseconds);
        internal bool IsValid
        {
            get
            {
                if (Volatile.Read(ref closed) != 0 || process == null) return false;
                int input, used;
                try { return desktop != IntPtr.Zero && GetUserObjectInformation(desktop, 6, out input, sizeof(int), out used)
                    && input == 0 && WaitForSingleObject(process, 0) == 258; }
                catch (ObjectDisposedException) { return false; }
            }
        }

        internal static string Executable
        {
            get
            {
                foreach (var root in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles })
                {
                    string path = Path.Combine(Environment.GetFolderPath(root), @"Microsoft\Edge\Application\msedge.exe");
                    if (File.Exists(path)) return path;
                }
                throw new FileNotFoundException("未找到系统安装的 Microsoft Edge。");
            }
        }

        internal static string ChromeExecutable
        {
            get
            {
                foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                    Environment.SpecialFolder.LocalApplicationData })
                {
                    string root = Environment.GetFolderPath(folder);
                    if (String.IsNullOrEmpty(root)) continue;
                    string file = Path.Combine(root, @"Google\Chrome\Application\chrome.exe");
                    if (File.Exists(file) && (File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0) return file;
                }
                throw new FileNotFoundException("未在标准安装位置找到 Google Chrome。");
            }
        }

        [DllImport("kernel32.dll")] private static extern SafeFileHandle OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] private static extern bool IsProcessInJob(SafeFileHandle child, IntPtr task, out bool member);
        internal bool Owns(int pid)
        {
            if (!IsValid) return false;
            using (var handle = OpenProcess(0x1000, false, pid))
            {
                bool member;
                return !handle.IsInvalid && IsProcessInJob(handle, job, out member) && member && IsValid;
            }
        }

        private readonly bool borrowed;
        [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint id);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("advapi32.dll",SetLastError=true)] static extern bool OpenProcessToken(SafeFileHandle handle, uint rights, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError=true)] static extern bool GetTokenInformation(IntPtr token, int kind, out int value, int size, out int used);

        internal EdgeProcess(bool chrome = false, int relay = 0, string workerDesktop = null)
        {
            if (relay < 0 || relay > 65535 || chrome && relay == 0) throw new ArgumentException("无效的浏览任务。");
            borrowed = workerDesktop != null;
            if (borrowed && !chrome) throw new InvalidOperationException();
            string executable = borrowed ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"chromium","chrome-headless-shell.exe")
                : chrome ? ChromeExecutable : Executable;
            string id = Guid.NewGuid().ToString("N");
            folder = Path.Combine(Path.GetTempPath(), "LightSpace-Web-" + id);
            Directory.CreateDirectory(folder);
            try
            {
                Commands = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
                Replies = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
                job = CreateJobObject(IntPtr.Zero, null);
                Require(job != IntPtr.Zero);
                var limits = new ExtendedLimits();
                limits.Basic.Flags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                Require(SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(limits)));
                string desktopName = "LightSpaceWeb_" + id;
                if (borrowed)
                {
                    desktopName = workerDesktop.Substring(workerDesktop.LastIndexOf('\\') + 1);
                    desktop = GetThreadDesktop(GetCurrentThreadId());
                }
                else desktop = CreateDesktop(desktopName, IntPtr.Zero, IntPtr.Zero, 0, 0x00C3, IntPtr.Zero);
                Require(desktop != IntPtr.Zero);
                int input, used;
                Require(GetUserObjectInformation(desktop, 6, out input, sizeof(int), out used));
                if (input != 0) throw new InvalidOperationException("无法确认阅读器处于非输入桌面。");
                string route = relay == 0 ? "" :
                    " --proxy-server=\"http://127.0.0.1:" + relay + "\" --proxy-bypass-list=\"<-loopback>\"" +
                    " --disable-quic --disable-notifications --force-webrtc-ip-handling-policy=disable_non_proxied_udp" +
                    " --disable-features=MediaRouter,Translate,OptimizationHints --disable-domain-reliability";
                string command = "\"" + executable + "\" --headless=new --no-first-run --no-default-browser-check" + route +
                    " --disable-sync --disable-extensions --disable-background-networking --disable-component-update" +
                    " --disable-crash-reporter --disable-default-apps --disable-gpu --window-size=1152,800" +
                    " --hide-scrollbars --mute-audio --user-data-dir=\"" + folder + "\"" +
                    " --host-resolver-rules=\"MAP * ~NOTFOUND" + (relay == 0 ? "" : ", EXCLUDE 127.0.0.1") +
                    "\" --remote-debugging-pipe --remote-debugging-io-pipes=" +
                    Commands.GetClientHandleAsString() + "," + Replies.GetClientHandleAsString() + " about:blank";
                Launch(executable, command, desktopName);
                if (borrowed)
                {
                    IntPtr token;
                    Require(OpenProcessToken(process, 8, out token));
                    try
                    {
                        int elevation, bytes;
                        var admins = new System.Security.Principal.SecurityIdentifier(
                            System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null);
                        using(var child = new System.Security.Principal.WindowsIdentity(token))
                        using(var self = System.Security.Principal.WindowsIdentity.GetCurrent())
                            if (child.User!=self.User || child.Groups==null || child.Groups.Contains(admins) ||
                                !GetTokenInformation(token,18,out elevation,4,out bytes) || bytes!=4 || elevation!=1)
                                throw new InvalidOperationException("浏览器执行身份不匹配。");
                    }
                    finally { CloseHandle(token); }
                }
                Commands.DisposeLocalCopyOfClientHandle();
                Replies.DisposeLocalCopyOfClientHandle();
            }
            catch { Dispose(); throw; }
        }

        private void Launch(string exe, string command, string name)
        {
            // Keep the child on the station owning the newly created desktop,
            // including a noninteractive station assigned to another identity.
            var station = new StringBuilder(260);
            int used;
            if (!GetUserObjectInformation(GetProcessWindowStation(), 2, station, station.Capacity * 2, out used) ||
                station.Length == 0 || station.ToString().IndexOf('\\') >= 0)
                throw new InvalidOperationException("无法确认阅读桌面所属的窗口站。");
            IntPtr size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref size);
            var info = new StartupEx();
            info.Startup.Size = Marshal.SizeOf(info);
            info.Startup.Desktop = station + "\\" + name;
            IntPtr list = Marshal.AllocHGlobal(size);
            IntPtr handles = Marshal.AllocHGlobal(IntPtr.Size * 3);
            try
            {
                Require(InitializeProcThreadAttributeList(list, 2, 0, ref size));
                info.Attributes = list;
                Marshal.WriteIntPtr(handles, Commands.ClientSafePipeHandle.DangerousGetHandle());
                Marshal.WriteIntPtr(handles, IntPtr.Size, Replies.ClientSafePipeHandle.DangerousGetHandle());
                Marshal.WriteIntPtr(handles, IntPtr.Size * 2, job);
                Require(UpdateProcThreadAttribute(list, 0, new IntPtr(0x20002), handles, new IntPtr(IntPtr.Size * 2), IntPtr.Zero, IntPtr.Zero));
                // Atomic PROC_THREAD_ATTRIBUTE_JOB_LIST assignment also covers parent failure during launch.
                Require(UpdateProcThreadAttribute(list, 0, new IntPtr(0x2000D), IntPtr.Add(handles, IntPtr.Size * 2),
                    new IntPtr(IntPtr.Size), IntPtr.Zero, IntPtr.Zero));
                ProcessInfo child;
                IntPtr environment = EnvironmentForChild();
                try
                {
                    Require(CreateProcess(exe, new StringBuilder(command), IntPtr.Zero, IntPtr.Zero, true,
                        0x08080400, environment, folder, ref info, out child));
                }
                finally { Marshal.FreeHGlobal(environment); }
                CloseHandle(child.Thread);
                process = new SafeFileHandle(child.Process, true);
            }
            finally
            {
                if (info.Attributes != IntPtr.Zero) DeleteProcThreadAttributeList(list);
                Marshal.FreeHGlobal(handles);
                Marshal.FreeHGlobal(list);
            }
        }

        private IntPtr EnvironmentForChild()
        {
            var env = new System.Collections.Generic.SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in new[] { "SystemRoot", "SystemDrive", "windir", "ProgramFiles", "ProgramFiles(x86)",
                "ProgramW6432", "ProgramData", "Processor_Architecture", "NUMBER_OF_PROCESSORS" })
            {
                string value = Environment.GetEnvironmentVariable(key);
                if (value != null) env[key] = value;
            }
            env["TEMP"] = env["TMP"] = folder;
            if (borrowed)
            {
                env["USERPROFILE"]=folder;
                env["LOCALAPPDATA"]=Directory.CreateDirectory(Path.Combine(folder,"Local")).FullName;
                env["APPDATA"]=Directory.CreateDirectory(Path.Combine(folder,"Roaming")).FullName;
            }
            env["PATH"] = Environment.SystemDirectory;
            var block = new StringBuilder();
            foreach (var pair in env) block.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
            return Marshal.StringToHGlobalUni(block.ToString());
        }

        private static void Require(bool ok)
        {
            if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        public void Dispose()
        {
            lock (LazyInitializer.EnsureInitialized(ref cleanupGate))
            {
                if (cleanupFailure != null)
                    throw new InvalidOperationException("浏览器上次清理失败，请检查本次任务的临时配置。", cleanupFailure);
                if (Interlocked.Exchange(ref closed, 1) != 0) return;
                try { Cleanup(); }
                catch (Exception ex) { cleanupFailure = ex; throw; }
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetUserObjectInformation(IntPtr desktop, int index, out int status, int bytes, out int used);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder name, int bytes, out int used);
        [DllImport("user32.dll")] static extern IntPtr GetProcessWindowStation();

        private void Cleanup()
        {
            bool stopped = true;
            if (job != IntPtr.Zero)
            {
                try
                {
                    TerminateJobObject(job, 1);
                    var wait = Stopwatch.StartNew();
                    Accounting state;
                    do
                    {
                        stopped = QueryInformationJobObject(job, 1, out state, Marshal.SizeOf(typeof(Accounting)), IntPtr.Zero)
                            && state.Active == 0;
                        if (!stopped) Thread.Sleep(25);
                    } while (!stopped && wait.ElapsedMilliseconds < 3500);
                }
                finally { CloseHandle(job); }
            }
            if (process != null) process.Dispose();
            if (Commands != null) Commands.Dispose();
            if (Replies != null) Replies.Dispose();
            if (!borrowed && desktop != IntPtr.Zero && !CloseDesktop(desktop)) stopped = false;
            if (!stopped) throw new InvalidOperationException("浏览器进程或桌面清理未确认。");
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (Directory.Exists(folder)) DeleteProfile(new DirectoryInfo(folder));
                    return;
                }
                catch (IOException) { if (attempt >= 12) break; }
                catch (UnauthorizedAccessException) { if (attempt >= 12) break; }
                // File release may lag process exit. Stay within the bounded stop
                // path and keep the failure sticky if the profile remains locked.
                Thread.Sleep(Math.Min(250,50*(attempt+1)));
            }
            throw new IOException("浏览器已停止，临时配置目录未完全清理。");
        }

        private static void DeleteProfile(DirectoryInfo directory)
        {
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("临时目录含重解析点。");
            foreach (FileInfo file in directory.GetFiles()) file.Delete();
            foreach (DirectoryInfo sub in directory.GetDirectories()) DeleteProfile(sub);
            directory.Delete();
        }

        [StructLayout(LayoutKind.Sequential)]
        struct JobLimits
        {
            internal long ProcessTime, JobTime;
            internal uint Flags;
            internal UIntPtr Min, Max;
            internal uint ProcessLimit;
            internal UIntPtr Affinity;
            internal uint Priority, Scheduling;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedLimits
        {
            internal JobLimits Basic;
            internal ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
            internal UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Accounting
        {
            internal long TotalUser, TotalKernel, PeriodUser, PeriodKernel;
            internal uint Faults, Total, Active, Terminated;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Startup
        {
            internal int Size;
            internal string Reserved, Desktop, Title;
            internal uint X, Y, Width, Height, Cols, Rows, Fill, Flags;
            internal short Show, ReservedBytes;
            internal IntPtr ReservedBuffer, Input, Output, Error;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct StartupEx { internal Startup Startup; internal IntPtr Attributes; }
        [StructLayout(LayoutKind.Sequential)]
        struct ProcessInfo { internal IntPtr Process, Thread; internal uint ProcessId, ThreadId; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcess(string file, StringBuilder command, IntPtr processInfo, IntPtr threadInfo,
            bool inherit, uint flags, IntPtr env, string directory, ref StartupEx info, out ProcessInfo child);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool UpdateProcThreadAttribute(IntPtr list, int flags, IntPtr key, IntPtr value, IntPtr size, IntPtr previous, IntPtr returned);
        [DllImport("kernel32.dll")] static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateJobObject(IntPtr attr, string name);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(IntPtr job, int info, ref ExtendedLimits limits, int len);
        [DllImport("kernel32.dll")] static extern bool TerminateJobObject(IntPtr job, uint code);
        [DllImport("kernel32.dll")] static extern bool QueryInformationJobObject(IntPtr job, int info, out Accounting data, int size, IntPtr len);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr sd);
        [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
    }
}
