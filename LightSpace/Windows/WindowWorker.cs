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
                if (args.Length != 3 || args[0] != "--frame-v2" ||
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
            var client = QuickCapture.WindowPixels.ClientArea(target.Handle, size);
            Action verify = delegate
            {
                if (target.Validate() != size || QuickCapture.WindowPixels.ClientArea(target.Handle, size) != client)
                    throw new FrameException(FrameError.Resized);
            };
            bool blank = false;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (attempt != 0) Thread.Sleep(40);
                verify();
                using (var image = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb))
                {
                    bool rendered;
                    using (var graphics = Graphics.FromImage(image))
                    {
                        IntPtr dc = graphics.GetHdc();
                        try
                        {
                            frame.BeforeRender();
                            verify();
                            rendered=PrintWindow(target.Handle,dc,2 /* PW_RENDERFULLCONTENT */);
#if WINDOW_RENDER_TEST
                            // Private test helper only. A compositor can satisfy
                            // PrintWindow without routing WM_PRINT to the owner.
                            System.IO.File.AppendAllText(System.IO.Path.Combine(
                                AppDomain.CurrentDomain.BaseDirectory,"render-attempts"),"x");
#endif
                        }
                        finally { graphics.ReleaseHdc(dc); }
                    }
                    verify();
                    if (!rendered) break;
                    bool uniform = QuickCapture.WindowPixels.IsUniform(image, client);
                    // A first frame can contain just the background brush, including
                    // colored backgrounds. Give the application time to paint details.
                    blank = uniform && IsBlankColor(image, client);
                    if (uniform && (attempt < 2 || blank))
                    {
                        continue;
                    }
                    frame.WriteImage(image, false, attempt != 0, uniform);
                    return;
                }
            }
#if GRAPHICS_CAPTURE
            verify();
            try
            {
                var extended = QuickCapture.WindowPixels.ExtendedFrame(target.Handle, size);
                using (var image = QuickCapture.GraphicsWindow.Take(target.Handle, delegate { frame.BeforeRender(); verify(); }))
                {
                    verify();
                    var area = QuickCapture.WindowPixels.GraphicsClient(target.Handle, size, client, extended, image.Size);
                    bool uniform = QuickCapture.WindowPixels.IsUniform(image, area);
                    if (uniform && IsBlankColor(image, area)) throw new FrameException(FrameError.Blank);
                    frame.WriteImage(image, true, true, uniform);
                    return;
                }
            }
            catch (FrameException) { throw; }
            catch (TimeoutException) { throw new FrameException(blank ? FrameError.Blank : FrameError.Timeout); }
            catch (Exception) { verify(); }
#endif
            throw new FrameException(blank ? FrameError.Blank : FrameError.Failed);
        }

        private static bool IsBlankColor(Bitmap image, Rectangle client)
        {
            int rgb = image.GetPixel(client.Left, client.Top).ToArgb() & 0xFFFFFF;
            return rgb == 0 || rgb == 0xFFFFFF;
        }

        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
        [DllImport("shcore.dll")] private static extern int SetProcessDpiAwareness(int awareness);
    }
}
