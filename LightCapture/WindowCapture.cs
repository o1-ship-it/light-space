using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace QuickCapture
{
    internal static class WindowCapture
    {
        private delegate bool Visitor(IntPtr hwnd, IntPtr state);
        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { internal int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool EnumWindows(Visitor visit, IntPtr state);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int capacity);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

        internal static Bitmap Take(string processName, string title)
        {
            if (String.IsNullOrWhiteSpace(processName) || (title != null && String.IsNullOrWhiteSpace(title)))
                throw new ArgumentException("Supply a process name and optionally a non-empty part of the window title.");
            processName = processName.Trim();
            if (processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                processName = processName.Substring(0, processName.Length - 4);
            if (processName.Length == 0) throw new ArgumentException("Missing process name.");
            var pids = new HashSet<int>();
            foreach (Process process in Process.GetProcessesByName(processName))
                using (process) pids.Add(process.Id);
            var titles = new List<string>();
            IntPtr target = IntPtr.Zero;
            int targetPid = 0;
            uint targetThread = 0;
            bool enumerated = EnumWindows(delegate(IntPtr hwnd, IntPtr state)
            {
                int pid, cloaked;
                uint thread = GetWindowThreadProcessId(hwnd, out pid);
                if (!pids.Contains(pid) || !IsWindowVisible(hwnd) ||
                    (DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out cloaked, sizeof(int)) == 0 && cloaked != 0))
                    return true;
                var buffer = new StringBuilder(1024);
                if (GetWindowText(hwnd, buffer, buffer.Capacity) == 0) return true;
                string label = buffer.ToString();
                if (title != null && label.IndexOf(title, StringComparison.OrdinalIgnoreCase) < 0) return true;
                titles.Add(label);
                target = hwnd;
                targetPid = pid;
                targetThread = thread;
                return true;
            }, IntPtr.Zero);
            if (!enumerated) throw new InvalidOperationException("Cannot verify all matching windows.");
            if (titles.Count == 0) throw new InvalidOperationException("No matching window on the current desktop.");
            if (titles.Count > 1 && titles.TrueForAll(t => String.Equals(t, titles[0], StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Multiple windows match (" + titles.Count + "). Their titles are identical. " +
                    "Make a title unique or select the exact window in LightSpace.");
            if (titles.Count > 1) throw new InvalidOperationException("Multiple windows match. Specify a more distinctive window title: " + String.Join(" | ", titles.ToArray()));
            Func<Size> verify = () => CheckTarget(target, targetPid, targetThread, titles[0]);
            Size expected = verify();
            Action check = delegate
            {
                if (verify() != expected) throw new InvalidOperationException("The selected window was resized.");
            };
            bool solid;
            var printed = WindowPixels.ReadVerified(delegate
            {
                Bitmap bitmap = new Bitmap(expected.Width, expected.Height, PixelFormat.Format32bppRgb);
                try
                {
                    bool rendered;
                    using (var graphics = Graphics.FromImage(bitmap))
                    {
                        IntPtr dc = graphics.GetHdc();
                        try { rendered = PrintWindow(target, dc, 2 /* PW_RENDERFULLCONTENT */); }
                        finally { graphics.ReleaseHdc(dc); }
                    }
                    if (!rendered) return null;
                    var result = bitmap;
                    bitmap = null;
                    return result;
                }
                finally { if (bitmap != null) bitmap.Dispose(); }
            }, check, out solid);
            if (printed != null) return printed;
#if GRAPHICS_CAPTURE
            // Retry only the selected HWND. Never read an area of the desktop.
            check();
            Bitmap fallback = null;
            try
            {
                try { fallback = System.Threading.Tasks.Task.Run(() => GraphicsWindow.Take(target)).GetAwaiter().GetResult(); }
                catch (Exception error)
                {
                    throw new InvalidOperationException(solid ? "Only a solid-color frame was received. The window contents could not be verified." :
                        "Neither capture method could render the selected window.", error);
                }
                check();
                if (WindowPixels.IsUniform(fallback))
                    throw new InvalidOperationException("Only a solid-color frame was received. The window contents could not be verified.");
                var result = fallback;
                fallback = null;
                return result;
            }
            finally { if (fallback != null) fallback.Dispose(); }
#else
            throw new InvalidOperationException(solid ? "Only a solid-color frame was received. The window contents could not be verified." :
                "The application could not render this window. This build lacks Windows Graphics Capture.");
#endif
        }

        private static Size CheckTarget(IntPtr target, int pid, uint thread, string title)
        {
            int currentPid, cloaked;
            if (GetWindowThreadProcessId(target, out currentPid) != thread || currentPid != pid || !IsWindowVisible(target) ||
                (DwmGetWindowAttribute(target, 14, out cloaked, sizeof(int)) == 0 && cloaked != 0))
                throw new InvalidOperationException("The selected window is no longer available.");
            if (IsIconic(target)) throw new InvalidOperationException("The target window is minimized. Restore it before capturing.");
            var currentTitle = new StringBuilder(1024);
            if (GetWindowText(target, currentTitle, currentTitle.Capacity) == 0 || currentTitle.ToString() != title)
                throw new InvalidOperationException("The selected window title changed. Please select it again.");
            uint affinity;
            if (GetWindowDisplayAffinity(target, out affinity) && affinity != 0)
                throw new InvalidOperationException("The window is protected from capture.");
            if (IsHungAppWindow(target)) throw new InvalidOperationException("The target application is not responding.");
            Rect rect;
            if (!GetWindowRect(target, out rect)) throw new InvalidOperationException("Cannot read window bounds.");
            int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0 || (long)width * height > 32 * 1024 * 1024)
                throw new InvalidOperationException("Unsupported window size.");
            return new Size(width, height);
        }
    }
}
