using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace QuickCapture
{
    internal static class WindowPixels
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Bounds { internal int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowInfo
        {
            internal int Size;
            internal Bounds Window, Client;
            internal uint Style, ExStyle, Status, BorderX, BorderY;
            internal ushort Atom, Version;
        }

        [DllImport("user32.dll")] private static extern bool GetWindowInfo(IntPtr hwnd, ref WindowInfo info);

        private static WindowInfo Inspect(IntPtr hwnd, Size expected)
        {
            // USER reports both rectangles in screen coordinates, including
            // mirrored windows. Never guess an inset from the title bar size.
            var info = new WindowInfo { Size = Marshal.SizeOf(typeof(WindowInfo)) };
            if (!GetWindowInfo(hwnd, ref info) || info.Window.Right - info.Window.Left != expected.Width ||
                info.Window.Bottom - info.Window.Top != expected.Height)
                throw new InvalidOperationException("Cannot verify window geometry.");
            return info;
        }

        private static Rectangle Relative(Bounds part, Bounds window)
        {
            checked
            {
                return new Rectangle(part.Left - window.Left, part.Top - window.Top,
                    part.Right - part.Left, part.Bottom - part.Top);
            }
        }

        internal static Rectangle ClientArea(IntPtr hwnd, Size expected)
        {
            var info = Inspect(hwnd, expected);
            var client = Relative(info.Client, info.Window);
            if (client.Width <= 0 || client.Height <= 0 || !new Rectangle(Point.Empty, expected).Contains(client))
                throw new InvalidOperationException("Cannot verify the window client area.");
            return client;
        }

#if GRAPHICS_CAPTURE
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int key, out Bounds rect, int size);

        internal static Rectangle ExtendedFrame(IntPtr hwnd, Size expected)
        {
            var info = Inspect(hwnd, expected);
            Bounds bounds;
            return DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out bounds, Marshal.SizeOf(typeof(Bounds))) == 0
                ? Relative(bounds, info.Window) : Rectangle.Empty;
        }

        internal static Rectangle GraphicsClient(IntPtr hwnd, Size expected, Rectangle client, Rectangle extended, Size image)
        {
            // WGC can omit the invisible resize margin. Accept only a unique
            // full-window or DWM mapping which contains the entire client.
            var frame = image == expected ? new Rectangle(Point.Empty, expected) : extended;
            if (extended != ExtendedFrame(hwnd, expected) || frame.Size != image ||
                (extended.Size == image && extended != frame) || !frame.Contains(client))
                throw new InvalidOperationException("Cannot verify the captured client area.");
            client.Offset(-frame.X, -frame.Y);
            return client;
        }
#endif

        // The legacy wire format has no quality field. Reject a persistently solid
        // surface, even though a real empty document can legitimately look like one.
        internal static Bitmap ReadVerified(Func<Bitmap> draw, Action verifyTarget, out bool solid, Rectangle? client = null)
        {
            solid = false;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (attempt > 0) System.Threading.Thread.Sleep(50);
                verifyTarget();
                Bitmap frame = draw();
                try
                {
                    verifyTarget();
                    if (frame == null) return null;
                    if (IsUniform(frame, client ?? new Rectangle(Point.Empty, frame.Size))) { solid = true; continue; }
                    var result = frame;
                    frame = null;
                    return result;
                }
                finally { if (frame != null) frame.Dispose(); }
            }
            return null;
        }

        // Confirm the entire client before judging a solid color. A sparse
        // document or terminal may have just one small mark outside a sample grid.
        internal static bool IsUniform(Bitmap image, Rectangle client)
        {
            if (client.Width <= 0 || client.Height <= 0 || !new Rectangle(Point.Empty, image.Size).Contains(client))
                throw new InvalidOperationException("Cannot verify the captured client area.");
            int rgb = image.GetPixel(client.Left, client.Top).ToArgb() & 0xFFFFFF;
            if ((image.GetPixel(client.Left + client.Width / 2, client.Top + client.Height / 2).ToArgb() & 0xFFFFFF) != rgb)
                return false;
            int[] row = new int[Math.Min(client.Width, 4096)];
            var data = image.LockBits(client,
                ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                for (int y = 0; y < data.Height; y++)
                {
                    for (int x = 0; x < data.Width; x += row.Length)
                    {
                        int length = Math.Min(row.Length, data.Width - x);
                        Marshal.Copy(IntPtr.Add(data.Scan0, checked(y * data.Stride + x * 4)), row, 0, length);
                        for (int i = 0; i < length; i++)
                            if ((row[i] & 0xFFFFFF) != rgb) return false;
                    }
                }
                return true;
            }
            finally { image.UnlockBits(data); }
        }
    }
}
