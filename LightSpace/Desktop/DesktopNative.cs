using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LightSpace
{
    internal static class DesktopNative
    {
        internal const int Width = 960;
        internal const int Height = 600;
        internal const int MaxTitle = 80;
        internal const int MaxBody = 2000;
        internal const byte Update = 1;
        internal const byte TurnPage = 2;
        internal const byte ReadSurface = 3;
        internal const int DigestLength = 32;
        internal static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        internal static string DesktopName(Guid key) { return "LightSpace_Note_" + key.ToString("N"); }
        internal static string PipeName(Guid key, bool capture) { return "LightSpace.Note." + key.ToString("N") + (capture ? ".frames" : ".edits"); }

        internal static void ValidateNote(string title, string body)
        {
            if (title == null || title.Length > MaxTitle)
                throw new ArgumentException("便笺标题最多 80 个字符。");
            if (body == null || body.Length > MaxBody)
                throw new ArgumentException("便笺正文最多 2000 个字符。");
            foreach (char c in title)
                if (Char.IsControl(c) || c == '\u2028' || c == '\u2029')
                    throw new ArgumentException("便笺标题只支持单行纯文本。");
            foreach (char c in body)
                if (Char.IsControl(c) && c != '\n' && c != '\r' && c != '\t')
                    throw new ArgumentException("便笺正文包含不支持的控制字符。");
            try { Utf8.GetByteCount(title); Utf8.GetByteCount(body); }
            catch (EncoderFallbackException) { throw new ArgumentException("便笺包含无效的 Unicode 字符。"); }
        }

        // Compare the RGB bytes, since GDI and PrintWindow may return different unused alpha bytes.
        internal static byte[] ReadPixels(Bitmap surface)
        {
            var data = new byte[Width * Height * 4];
            BitmapData pixels = surface.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                if (pixels.Stride != Width * 4) throw new InvalidOperationException("便笺像素格式不匹配。");
                Marshal.Copy(pixels.Scan0, data, 0, data.Length);
            }
            finally { surface.UnlockBits(pixels); }
            for (int i = 3; i < data.Length; i += 4) data[i] = 0;
            return data;
        }

        internal static byte[] Digest(Bitmap surface) { return Digest(ReadPixels(surface)); }

        internal static byte[] Digest(byte[] pixels)
        {
            using (var sha = SHA256.Create()) return sha.ComputeHash(pixels);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct Startup
        {
            internal int size;
            internal string reserved, desktop, title;
            internal int x, y, width, height, columns, rows, fill, flags;
            internal ushort show, reservedLength;
            internal IntPtr reservedData, input, output, error;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupEx
        {
            internal Startup basic;
            internal IntPtr attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Child
        {
            internal IntPtr process, thread;
            internal uint pid, tid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobLimits
        {
            internal long processTime, jobTime;
            internal uint flags;
            internal UIntPtr minimumSet, maximumSet;
            internal uint activeProcesses;
            internal UIntPtr affinity;
            internal uint priority, scheduling;
            internal ulong readOps, writeOps, otherOps, readBytes, writeBytes, otherBytes;
            internal UIntPtr processMemory, jobMemory, peakProcessMemory, peakJobMemory;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref JobLimits limits, int length);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref uint limits, int length);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(string application, StringBuilder command, IntPtr processAttributes,
            IntPtr threadAttributes, bool inherit, int flags, IntPtr environment, string cwd, ref StartupEx startup, out Child child);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool UpdateProcThreadAttribute(IntPtr list, int flags, IntPtr key, IntPtr value,
            IntPtr size, IntPtr previous, IntPtr returned);
        [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport("kernel32.dll")] internal static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
        [DllImport("kernel32.dll")] internal static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")] internal static extern uint GetCurrentProcessId();
        [DllImport("kernel32.dll")] internal static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll")] internal static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);
        [DllImport("kernel32.dll")] internal static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr security);
        [DllImport("user32.dll", SetLastError = true)] internal static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("user32.dll")] private static extern IntPtr GetProcessWindowStation();
        [DllImport("user32.dll")] internal static extern IntPtr GetThreadDesktop(uint thread);
        [DllImport("user32.dll")] internal static extern bool SetProcessDPIAware();
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder value, int capacity, out int needed);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetUserObjectInformation(IntPtr handle, int index, out int value, int capacity, out int needed);
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] internal static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);

        internal static bool DefaultDesktop()
        {
            IntPtr handle=GetThreadDesktop(GetCurrentThreadId());
            var name=new StringBuilder(128);
            int needed;
            return handle!=IntPtr.Zero && GetUserObjectInformation(handle,2,name,name.Capacity*2,out needed) &&
                String.Equals(name.ToString(),"Default",StringComparison.OrdinalIgnoreCase);
        }

        internal static void VerifyDesktop(string expected)
        {
            IntPtr handle = GetThreadDesktop(GetCurrentThreadId());
            var name = new StringBuilder(128);
            int needed;
            if (handle == IntPtr.Zero || !GetUserObjectInformation(handle, 2, name, name.Capacity * 2, out needed) ||
                !String.Equals(name.ToString(), expected, StringComparison.Ordinal))
                throw new InvalidOperationException("独立桌面校验失败，已停止便笺。");
            EnsureNonInput(handle);
        }

        // The caller may run on a noninteractive logon station. Resolve the station
        // which actually owns the freshly created desktop. Never assume WinSta0.
        internal static string LocalDesktopPath(string desktop)
        {
            var name = new StringBuilder(260);
            int needed;
            if (!GetUserObjectInformation(GetProcessWindowStation(), 2, name, name.Capacity * 2, out needed) ||
                name.Length == 0 || name.ToString().IndexOf('\\') >= 0)
                throw new InvalidOperationException("无法确认便笺桌面所属的窗口站。");
            return name + "\\" + desktop;
        }

        internal static void EnsureNonInput(IntPtr desktop)
        {
            int receivesInput, needed;
            const int userObjectIo = 6;
            if (!GetUserObjectInformation(desktop, userObjectIo, out receivesInput, sizeof(int), out needed) || receivesInput != 0)
                throw new InvalidDataException("无法确认便笺处于独立的非输入桌面。");
        }

        internal static SafeFileHandle NewJob(bool privateBrowser = false, bool localApplication = false)
        {
            var job = CreateJobObject(IntPtr.Zero, null);
            if (job.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                const uint killOnClose = 0x2000, activeLimit = 8;
                var limits = new JobLimits { flags = killOnClose | activeLimit, activeProcesses = privateBrowser ? 40u : localApplication ? 24u : 2u };
                if (!SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(typeof(JobLimits))))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                // Firefox is already on an invisible station with a separate standard user.
                // Its sandbox uses nested jobs and manages its own renderer UI limits.
                if (privateBrowser) return job;
                // Restrict foreign USER handles, clipboard, system settings, display and desktop changes.
                uint uiLimits = 1 | 2 | 4 | 8 | 16 | 64 | 128;
                if (!SetInformationJobObject(job, 4, ref uiLimits, sizeof(uint)))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                return job;
            }
            catch { job.Dispose(); throw; }
        }

        internal static Child Launch(SafeFileHandle job, Guid key, bool capture)
        {
            string root = AppDomain.CurrentDomain.BaseDirectory;
            string path = Path.Combine(root, "LightSpace.Desktop.exe");
            if (!File.Exists(path)) throw new InvalidOperationException("缺少 LightSpace.Desktop.exe，请重新构建轻境。");
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            return LaunchChild(job, path, key.ToString("N") + " " + GetCurrentProcessId() + (capture ? " capture" : " note"),
                LocalDesktopPath(DesktopName(key)), root, "SystemRoot=" + windows + "\0WINDIR=" + windows + "\0\0");
        }

        // Only the local operator or a fixed internal backend chooses the executable.
        // This is not exposed to MCP. Never use the shell, elevation or handle inheritance.
        internal static Child LaunchChild(SafeFileHandle job, string path, string args, string desktopPath, string root, string block,
            AnonymousPipeServerStream commands = null, AnonymousPipeServerStream replies = null)
        {
            if (!Path.IsPathRooted(path) || path.IndexOf('"') >= 0 || String.IsNullOrEmpty(desktopPath) ||
                desktopPath.IndexOf(@"\LightSpace_", StringComparison.Ordinal) < 1)
                throw new ArgumentException("无效的后台启动参数。");
            bool withPipes = commands != null;
            if (withPipes != (replies != null) || withPipes && (!commands.CanWrite || !replies.CanRead))
                throw new ArgumentException("Expected one command pipe and one reply pipe.");
            int attributesNeeded = withPipes ? 2 : 1;
            var startup = new StartupEx();
            startup.basic.size = Marshal.SizeOf(typeof(StartupEx));
            startup.basic.desktop = desktopPath;
            var command = new StringBuilder("\"" + path + "\"" + (String.IsNullOrEmpty(args) ? "" : " " + args));
            IntPtr size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, attributesNeeded, 0, ref size);
            if (size == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            IntPtr attributes = IntPtr.Zero, jobs = IntPtr.Zero, environment = IntPtr.Zero;
            bool held = false, initialized = false;
            try
            {
                // Assign at creation, so a broker crash cannot strand a suspended process.
                job.DangerousAddRef(ref held);
                attributes = Marshal.AllocHGlobal(size);
                jobs = Marshal.AllocHGlobal(IntPtr.Size * (withPipes ? 3 : 1));
                if (block != null) environment = Marshal.StringToHGlobalUni(block);
                Marshal.WriteIntPtr(jobs, job.DangerousGetHandle());
                if (!InitializeProcThreadAttributeList(attributes, attributesNeeded, 0, ref size))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                initialized = true;
                startup.attributes = attributes;
                const int jobList = 0x2000D, extendedStartup = 0x80000, unicode = 0x400, noConsole = 0x08000000;
                if (!UpdateProcThreadAttribute(attributes, 0, new IntPtr(jobList), jobs, new IntPtr(IntPtr.Size),
                                               IntPtr.Zero, IntPtr.Zero))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                // Only the new document editor gets the two client ends. No job,
                // broker pipe, window station or desktop handle is inherited.
                if (withPipes)
                {
                    var ends = IntPtr.Add(jobs, IntPtr.Size);
                    Marshal.WriteIntPtr(ends, commands.ClientSafePipeHandle.DangerousGetHandle());
                    Marshal.WriteIntPtr(ends, IntPtr.Size, replies.ClientSafePipeHandle.DangerousGetHandle());
                    if (!UpdateProcThreadAttribute(attributes, 0, new IntPtr(0x20002), ends,
                        new IntPtr(2 * IntPtr.Size), IntPtr.Zero, IntPtr.Zero))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                Child child;
                if (!CreateProcess(path, command, IntPtr.Zero, IntPtr.Zero, withPipes, extendedStartup | unicode | noConsole,
                                   environment, root, ref startup, out child))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                CloseHandle(child.thread);
                return child;
            }
            finally
            {
                if (initialized) DeleteProcThreadAttributeList(attributes);
                Marshal.FreeHGlobal(attributes);
                Marshal.FreeHGlobal(jobs);
                Marshal.FreeHGlobal(environment);
                if (held) job.DangerousRelease();
            }
        }
    }
}
