using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LightSpace
{
    // The child returns only a known exit code, never a host window caption or an exception string.
    internal enum FrameError
    {
        None, InvalidTarget, TitleChanged, Hidden, Minimized, Protected, Hung, TooLarge,
        Resized, Unavailable, Blank, Failed, Timeout, Cancelled, Busy, MonitorFailed, Expired, WrongDesktop, CleanupFailed
    }

    internal sealed class FrameException : InvalidOperationException
    {
        internal readonly FrameError Code;

        internal FrameException(FrameError code) : base(Describe(code)) { Code = code; }

        private static string Describe(FrameError code)
        {
            switch (code)
            {
                case FrameError.InvalidTarget: return "窗口已关闭或身份已变化，请重新选择。";
                case FrameError.TitleChanged: return "窗口标题已变化，请重新确认共享目标。";
                case FrameError.Hidden: return "窗口已隐藏或不在当前虚拟桌面。";
                case FrameError.Minimized: return "目标窗口已最小化，请手动还原后再试。";
                case FrameError.Protected: return "目标窗口已启用截图保护。";
                case FrameError.Hung: return "目标应用暂时无响应。";
                case FrameError.TooLarge: return "窗口尺寸无效或超过 3200 万像素。";
                case FrameError.Resized: return "截图期间窗口尺寸发生变化，请重试。";
                case FrameError.Unavailable: return "无法核实目标窗口的状态，请重新选择。";
                case FrameError.Blank: return "连续获得纯黑或纯白画面，无法确认内容，已丢弃。";
                case FrameError.Timeout: return "窗口截图超时，已停止本次采集。";
                case FrameError.Cancelled: return "窗口授权已结束。";
                case FrameError.Busy: return "正在为这个窗口截图，请稍后再试。";
                case FrameError.MonitorFailed: return "无法跟踪窗口生命周期，已停止共享。";
                case FrameError.Expired: return "窗口列表已过期，请刷新并重新选择。";
                case FrameError.WrongDesktop: return "窗口不在已授权的桌面。";
                case FrameError.CleanupFailed: return "窗口共享已停止，采集进程或观察线程的清理状态待确认。";
                default: return "窗口未能提供可用画面，请确认应用支持后台截图。";
            }
        }
    }

    // The broker holds an anonymous, one-frame section. It is the only handle
    // inherited by the short-lived renderer. Both parties must agree on v2.
    internal sealed class WindowFrame : IDisposable
    {
        private const int Permit = 64, Header = 72;
        private int attempts;
        private const int Request = 0x4c534311, Response = 0x4c534312;
        private readonly MemoryMappedFile mapping;
        private IntPtr view;
        private readonly int capacity;
        internal IntPtr Handle { get { return mapping.SafeMemoryMappedFileHandle.DangerousGetHandle(); } }
        internal int Capacity { get { return capacity; } }

        internal WindowFrame(WindowTarget target, Size size)
        {
            WindowTarget.CheckSize(size);
            capacity = checked(Header + 4 * size.Width * size.Height);
            mapping = MemoryMappedFile.CreateNew(null, capacity, MemoryMappedFileAccess.ReadWrite);
            try
            {
                Map(Handle);
                Marshal.WriteInt32(view, Request);
                Marshal.WriteInt32(view, Permit, 0);
                Marshal.WriteInt64(view, 8, target.Handle.ToInt64());
                Marshal.WriteInt32(view, 16, size.Width);
                Marshal.WriteInt32(view, 20, size.Height);
                Marshal.Copy(target.Fingerprint, 0, IntPtr.Add(view, 24), 32);
                Marshal.WriteInt32(view, 56, target.Pid);
                Marshal.WriteInt32(view, 60, unchecked((int)target.ThreadId));
            }
            catch { Dispose(); throw; }
        }

        internal WindowFrame(IntPtr handle, int length)
        {
            if (length <= Header || length > Header + 4 * 32000000)
                throw new FrameException(FrameError.Failed);
            capacity = length;
            Map(handle);
        }

        private void Map(IntPtr handle)
        {
            view = MapViewOfFile(handle, 6 /* READ | WRITE */, 0, 0, new UIntPtr((uint)capacity));
            if (view == IntPtr.Zero) throw new FrameException(FrameError.Failed);
        }

        internal Size Dimensions()
        {
            Size size = new Size(Marshal.ReadInt32(view, 16), Marshal.ReadInt32(view, 20));
            WindowTarget.CheckSize(size);
            if ((long)size.Width * size.Height * 4 > capacity - Header)
                throw new FrameException(FrameError.Resized);
            return size;
        }

        internal WindowTarget ReadRequest()
        {
            if (Marshal.ReadInt32(view) != Request) throw new FrameException(FrameError.Failed);
            var expected = new byte[32];
            Marshal.Copy(IntPtr.Add(view, 24), expected, 0, expected.Length);
            Size actual;
            var target = WindowTarget.Inspect(new IntPtr(Marshal.ReadInt64(view, 8)),
                Marshal.ReadInt32(view, 56), unchecked((uint)Marshal.ReadInt32(view, 60)), out actual);
            target.Match(expected);
            if (actual != Dimensions()) throw new FrameException(FrameError.Resized);
            return target;
        }

        // An aligned, single-writer-at-a-time word in this anonymous section.
        // Odd values request a new print. Even values acknowledge exactly that
        // call. A retry cannot consume a grant for a preceding attempt.
        internal void BeforeRender()
        {
            if (mapping!=null || attempts>=4 || Marshal.ReadInt32(view,Permit)!=attempts*2)
                throw new FrameException(FrameError.Failed);
            int signal=2*(++attempts)-1;
            var wait=Stopwatch.StartNew();
            Marshal.WriteInt32(view,Permit,signal);
            for (;;)
            {
                int reply=Marshal.ReadInt32(view,Permit);
                if (wait.ElapsedMilliseconds>=1000) throw new FrameException(FrameError.Timeout);
                if (reply==signal+1) return;
                if (reply!=signal) throw new FrameException(FrameError.Failed);
                System.Threading.Thread.Sleep(2);
            }
        }

        internal void PermitRender(Action authorize)
        {
            int signal=Marshal.ReadInt32(view,Permit);
            if (mapping==null || (signal!=attempts*2 && signal!=attempts*2+1))
                throw new FrameException(FrameError.Failed);
            if (signal==attempts*2) return;
            if (attempts>=4) throw new FrameException(FrameError.Failed);
            authorize();
            Marshal.WriteInt32(view,Permit,2*(++attempts));
        }

        internal void WriteImage(Bitmap image, bool graphicsCapture, bool retried, bool uniform)
        {
            WindowTarget.CheckSize(image.Size);
            if ((long)image.Width * image.Height * 4 > capacity - Header)
                throw new FrameException(FrameError.Resized);
            Marshal.WriteInt32(view, 16, image.Width);
            Marshal.WriteInt32(view, 20, image.Height);
            Marshal.WriteByte(view, 4, graphicsCapture ? (byte)1 : (byte)0);
            Marshal.WriteByte(view, 5, retried ? (byte)1 : (byte)0);
            Marshal.WriteByte(view, 6, uniform ? (byte)1 : (byte)0);
            Transfer(image, true);
            Marshal.WriteInt32(view, Response);
        }

        internal Bitmap ReadImage(out string source, out string quality)
        {
            if (attempts<=0 || Marshal.ReadInt32(view,Permit)!=attempts*2 || Marshal.ReadInt32(view)!=Response)
                throw new FrameException(FrameError.Failed);
            source = Marshal.ReadByte(view, 4) == 1 ? "Windows Graphics Capture" : "PrintWindow";
            quality = Marshal.ReadByte(view, 6) == 1 ? "单色画面，需确认" :
                Marshal.ReadByte(view, 5) == 1 ? "重试后获取" : "已获取";
            Size size = Dimensions();
            var image = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
            try { Transfer(image, false); return image; }
            catch { image.Dispose(); throw; }
        }

        private void Transfer(Bitmap bitmap, bool write)
        {
            var bits = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size),
                write ? ImageLockMode.ReadOnly : ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            try
            {
                int stride = checked(bitmap.Width * 4);
                if (bits.Stride != stride) throw new FrameException(FrameError.Failed);
                IntPtr content = IntPtr.Add(view, Header);
                CopyMemory(write ? content : bits.Scan0, write ? bits.Scan0 : content,
                    new UIntPtr(checked((uint)(stride * bitmap.Height))));
            }
            finally { bitmap.UnlockBits(bits); }
        }

        public void Dispose()
        {
            if (view != IntPtr.Zero) { UnmapViewOfFile(view); view = IntPtr.Zero; }
            if (mapping != null) mapping.Dispose();
        }

        [DllImport("kernel32.dll")] private static extern IntPtr MapViewOfFile(IntPtr handle, uint access, uint high, uint low, UIntPtr bytes);
        [DllImport("kernel32.dll")] private static extern bool UnmapViewOfFile(IntPtr address);
        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")] private static extern void CopyMemory(IntPtr destination, IntPtr source, UIntPtr count);
    }

    internal sealed class WindowTarget
    {
        internal readonly string Title, ProcessName, Description;
        internal readonly IntPtr Handle;
        internal readonly int Pid;
        internal readonly uint ThreadId;
        internal readonly string Desktop;
        internal readonly byte[] Fingerprint;
        private readonly long enumeratedAt;

        private WindowTarget(IntPtr handle, int pid, uint threadId, string desktop, long start,
                             string process, string className, string title, Size size, Point position)
        {
            Title = title;
            ProcessName = process;
            Handle = handle;
            Pid = pid;
            ThreadId = threadId;
            Desktop = desktop;
            enumeratedAt = Stopwatch.GetTimestamp();
            Description = String.Format("#{0:X} · {1}×{2} · ({3}, {4}) · {5}",
                handle.ToInt64(), size.Width, size.Height, position.X, position.Y, process);
            // The helper only needs to compare this snapshot. Keep titles out of command lines.
            using (var bytes = new MemoryStream())
            using (var writer = new BinaryWriter(bytes))
            using (var hash = SHA256.Create())
            {
                writer.Write(handle.ToInt64());
                writer.Write(pid);
                writer.Write(threadId);
                writer.Write(start);
                writer.Write(desktop);
                writer.Write(className);
                writer.Write(process);
                writer.Write(title);
                writer.Flush();
                Fingerprint = hash.ComputeHash(bytes.GetBuffer(), 0, checked((int)bytes.Length));
            }
        }

        public override string ToString() { return Title + "  —  " + Description; }

        internal void CheckFreshSelection()
        {
            if (Stopwatch.GetTimestamp() - enumeratedAt > 120L * Stopwatch.Frequency)
                throw new FrameException(FrameError.Expired);
        }

        internal bool HasSameOwner()
        {
            int pid;
            return GetWindowThreadProcessId(Handle, out pid) == ThreadId && pid == Pid;
        }

        internal static WindowTarget[] List(int requiredPid)
        {
            var windows = new List<WindowTarget>();
            int self;
            using (var process = Process.GetCurrentProcess()) self = process.Id;
            bool ok = EnumWindows(delegate(IntPtr hwnd, IntPtr ignored)
            {
                int pid;
                uint tid = GetWindowThreadProcessId(hwnd, out pid);
                if (tid == 0 || pid == self ||
                    (requiredPid != 0 && pid != requiredPid) || !IsWindowVisible(hwnd)) return true;
                try
                {
                    Size size;
                    windows.Add(Inspect(hwnd, pid, tid, out size, true));
                }
                catch (FrameException) { /* Do not offer inaccessible or ineligible windows. */ }
                catch (ArgumentException) { /* The process path is not a supported local path. */ }
                return true;
            }, IntPtr.Zero);
            if (!ok) throw new FrameException(FrameError.Unavailable);
            return windows.ToArray();
        }

        internal Size Validate()
        {
            Size size;
            var current = Inspect(Handle, Pid, ThreadId, out size);
            if (current.Title != Title) throw new FrameException(FrameError.TitleChanged);
            current.Match(Fingerprint);
            return size;
        }

        internal void Match(byte[] expected)
        {
            if (expected == null || expected.Length != Fingerprint.Length)
                throw new FrameException(FrameError.InvalidTarget);
            for (int i = 0; i < Fingerprint.Length; i++)
                if (expected[i] != Fingerprint[i]) throw new FrameException(FrameError.InvalidTarget);
        }

        internal static WindowTarget Inspect(IntPtr handle, int expectedPid, uint expectedThread,
            out Size size, bool justEnumerated = false)
        {
            int pid;
            uint threadId = GetWindowThreadProcessId(handle, out pid);
            if (threadId == 0 || pid <= 0 || pid != expectedPid || threadId != expectedThread ||
                GetAncestor(handle, 2 /* GA_ROOT */) != handle ||
                handle == GetDesktopWindow() || handle == GetShellWindow())
                throw new FrameException(FrameError.InvalidTarget);
            IntPtr currentDesktop = GetThreadDesktop(GetCurrentThreadId());
            string desktop = DesktopName(currentDesktop);
            if (!justEnumerated)
            {
                // GetThreadDesktop can be inaccessible for a foreign thread.
                // Match only the handle on the caller's own desktop instead.
                bool present = false;
                EnumDesktopWindows(currentDesktop, delegate(IntPtr candidate, IntPtr ignored)
                {
                    present = candidate == handle;
                    return !present;
                }, IntPtr.Zero);
                if (!present) throw new FrameException(FrameError.WrongDesktop);
            }
            if (IsIconic(handle)) throw new FrameException(FrameError.Minimized);
            if (!IsWindowVisible(handle)) throw new FrameException(FrameError.Hidden);
            int cloaked;
            if (DwmGetWindowAttribute(handle, 14 /* DWMWA_CLOAKED */, out cloaked, sizeof(int)) != 0)
                throw new FrameException(FrameError.Unavailable);
            if (cloaked != 0) throw new FrameException(FrameError.Hidden);
            uint affinity;
            // Windows may not report display affinity for a non-layered window.
            if (GetWindowDisplayAffinity(handle, out affinity) && affinity != 0)
                throw new FrameException(FrameError.Protected);
            if (IsHungAppWindow(handle)) throw new FrameException(FrameError.Hung);

            var caption = new StringBuilder(4096);
            int length = GetWindowText(handle, caption, caption.Capacity);
            if (length <= 0 || length == caption.Capacity - 1 || String.IsNullOrWhiteSpace(caption.ToString()))
                throw new FrameException(FrameError.Unavailable);
            var className = new StringBuilder(512);
            if (GetClassName(handle, className, className.Capacity) == 0)
                throw new FrameException(FrameError.InvalidTarget);
            // The UI is system-DPI-aware and the renderer is per-monitor aware.
            // Use physical window bounds on both, even on mixed-scale monitors.
            Bounds bounds;
            IntPtr previous = SetThreadDpiAwarenessContext(new IntPtr(-3));
            if (previous == IntPtr.Zero) throw new FrameException(FrameError.Unavailable);
            try
            {
                if (!GetWindowRect(handle, out bounds)) throw new FrameException(FrameError.InvalidTarget);
            }
            finally { SetThreadDpiAwarenessContext(previous); }
            size = new Size(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
            CheckSize(size);
            string name;
            long start, exit, kernel, user;
            using (var process = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid))
            {
                int capacity = 1024;
                var image = new StringBuilder(capacity);
                if (process.IsInvalid || !GetProcessTimes(process, out start, out exit, out kernel, out user) ||
                    !QueryFullProcessImageName(process, 0, image, ref capacity))
                    throw new FrameException(FrameError.Unavailable);
                name = Path.GetFileNameWithoutExtension(image.ToString());
            }
            int owner;
            if (GetWindowThreadProcessId(handle, out owner) != threadId || owner != pid)
                throw new FrameException(FrameError.InvalidTarget);
            return new WindowTarget(handle, pid, threadId, desktop, start, name, className.ToString(),
                caption.ToString(), size, new Point(bounds.Left, bounds.Top));
        }

        internal static void CheckSize(Size size)
        {
            if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > 32000000)
                throw new FrameException(FrameError.TooLarge);
        }

        private static string DesktopName(IntPtr desktop)
        {
            var name = new StringBuilder(1024);
            int needed;
            if (desktop == IntPtr.Zero || !GetUserObjectInformation(desktop, 2 /* UOI_NAME */, name,
                name.Capacity * sizeof(char), out needed) || name.Length == 0)
                throw new FrameException(FrameError.WrongDesktop);
            return name.ToString();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Bounds { internal int Left, Top, Right, Bottom; }
        private delegate bool Visitor(IntPtr hwnd, IntPtr param);
        [DllImport("user32.dll")] private static extern bool EnumWindows(Visitor visitor, IntPtr param);
        [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(IntPtr desktop, Visitor visitor, IntPtr param);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint tid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder value, int length, out int needed);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flag);
        [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int length);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int length);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Bounds bounds);
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(int access, bool inherit, int pid);
        [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeProcessHandle process, out long start, out long exit, out long kernel, out long user);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(SafeProcessHandle process, int flags, StringBuilder name, ref int size);
    }
}
