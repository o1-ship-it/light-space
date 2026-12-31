using System;
using System.IO;
using System.Runtime.InteropServices;

namespace LightSpace
{
    // Test-only helper. No picker, PrintWindow or desktop-copy path.
    internal static class WindowGraphicsProbe
    {
        [MTAThread]
        private static int Main(string[] args)
        {
            try
            {
                if (args.Length != 3 || args[0] != "--frame-v2") return (int)FrameError.Failed;
                SetProcessDpiAwareness(2);
                using (var frame = new WindowFrame(new IntPtr(Int64.Parse(args[1])), Int32.Parse(args[2])))
                {
                    var target = frame.ReadRequest();
                    using (var image = QuickCapture.GraphicsWindow.Take(target.Handle,frame.BeforeRender))
                    {
                        if (target.Validate() != frame.Dimensions()) return (int)FrameError.Resized;
                        frame.WriteImage(image, true, false, false);
                    }
                }
                return 0;
            }
            catch (FrameException ex) { return (int)ex.Code; }
            catch (NotSupportedException) { return (int)FrameError.Unavailable; }
            catch (TimeoutException) { return (int)FrameError.Timeout; }
            catch (Exception ex)
            {
                // Record only API name, type and HRESULT in the test directory.
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "graphics.status"),
                    (ex.TargetSite == null ? "" : ex.TargetSite.Name + " ") +
                    ex.GetType().Name + " 0x" + ex.HResult.ToString("X8"));
                return (int)FrameError.Failed;
            }
        }

        [DllImport("shcore.dll")] private static extern int SetProcessDpiAwareness(int awareness);
    }
}
