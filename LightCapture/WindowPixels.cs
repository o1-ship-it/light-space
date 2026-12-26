using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace QuickCapture
{
    internal static class WindowPixels
    {
        // The legacy wire format has no quality field. Reject a persistently solid
        // surface, even though a real empty document can legitimately look like one.
        internal static Bitmap ReadVerified(Func<Bitmap> draw, Action verifyTarget, out bool solid)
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
                    if (IsUniform(frame)) { solid = true; continue; }
                    var result = frame;
                    frame = null;
                    return result;
                }
                finally { if (frame != null) frame.Dispose(); }
            }
            return null;
        }

        // Confirm the entire surface before judging a solid color. A sparse
        // document or terminal may have just one small mark outside a sample grid.
        internal static bool IsUniform(Bitmap image)
        {
            int rgb = image.GetPixel(0, 0).ToArgb() & 0xFFFFFF;
            if ((image.GetPixel(image.Width / 2, image.Height / 2).ToArgb() & 0xFFFFFF) != rgb)
                return false;
            int[] row = new int[Math.Min(image.Width, 4096)];
            var data = image.LockBits(new Rectangle(Point.Empty, image.Size),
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
