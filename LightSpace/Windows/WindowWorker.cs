using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;

namespace LightSpace
{
    // Starts only for one validated request. An independent process bounds
    // PrintWindow, whose synchronous call can block inside another application.
    internal static class WindowWorker
    {
        [MTAThread]
        internal static int Main(string[] args)
        {
            try
            {
                long handle;
                int capacity;
                if (args.Length != 3 || args[0] != "--frame-v1" ||
                    !Int64.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out handle) ||
                    !Int32.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out capacity))
                    return (int)FrameError.Failed;
                SetProcessDpiAwareness(2);
                using (var frame = new WindowFrame(new IntPtr(handle), capacity))
                    Capture(frame);
                return (int)FrameError.None;
            }
            catch (FrameException error) { return (int)error.Code; }
            catch { return (int)FrameError.Failed; }
        }

        private static void Capture(WindowFrame frame)
        {
            var target = frame.ReadRequest();
            var size = frame.Dimensions();
            bool blank = false;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (attempt != 0) Thread.Sleep(40);
                Verify(target, size);
                using (var image = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb))
                {
                    bool rendered;
                    using (var graphics = Graphics.FromImage(image))
                    {
                        IntPtr dc = graphics.GetHdc();
                        try { rendered = PrintWindow(target.Handle, dc, 2 /* PW_RENDERFULLCONTENT */); }
                        finally { graphics.ReleaseHdc(dc); }
                    }
                    Verify(target, size);
                    if (!rendered) break;
                    bool uniform = QuickCapture.WindowPixels.IsUniform(image);
                    // A first frame can contain just the background brush, including
                    // colored backgrounds. Give the application time to paint details.
                    if (uniform && (attempt < 2 || IsBlankColor(image)))
                    {
                        blank = IsBlankColor(image);
                        continue;
                    }
                    frame.WriteImage(image, false, attempt != 0, uniform);
                    return;
                }
            }
#if GRAPHICS_CAPTURE
            Verify(target, size);
            try
            {
                using (var image = QuickCapture.GraphicsWindow.Take(target.Handle))
                {
                    Verify(target, size);
                    bool uniform = QuickCapture.WindowPixels.IsUniform(image);
                    if (uniform && IsBlankColor(image)) throw new FrameException(FrameError.Blank);
                    frame.WriteImage(image, true, true, uniform);
                    return;
                }
            }
            catch (FrameException) { throw; }
            catch (TimeoutException) { throw new FrameException(blank ? FrameError.Blank : FrameError.Timeout); }
            catch (Exception) { Verify(target, size); }
#endif
            throw new FrameException(blank ? FrameError.Blank : FrameError.Failed);
        }

        private static void Verify(WindowTarget target, Size expected)
        {
            if (target.Validate() != expected) throw new FrameException(FrameError.Resized);
        }

        private static bool IsBlankColor(Bitmap image)
        {
            int rgb = image.GetPixel(0, 0).ToArgb() & 0xFFFFFF;
            return rgb == 0 || rgb == 0xFFFFFF;
        }

        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
        [DllImport("shcore.dll")] private static extern int SetProcessDpiAwareness(int awareness);
    }
}
