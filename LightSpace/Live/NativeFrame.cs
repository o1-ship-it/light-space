using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace LightSpace
{
    internal static partial class ManagedFrames
    {
        // A managed app may own ordinary Win32 HWNDs too, including modal dialogs.
        // WM_PRINT needs a DC in the drawing process. Never send it across process
        // boundaries, show a hidden window or copy screen pixels.
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr target,uint message,IntPtr dc,IntPtr flags);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern int GetWindowLong(IntPtr target,int index);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr target);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr target,ref Point origin);
        [StructLayout(LayoutKind.Sequential)]
        private struct Bounds { internal int Left,Top,Right,Bottom; }
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr target,out Bounds bounds);

        private static bool Layout(IntPtr handle,out Rectangle area,out Rectangle clip)
        {
            area=clip=Rectangle.Empty;
            uint pid;
            var thread=DesktopNative.GetWindowThreadProcessId(handle,out pid);
            Bounds bounds;
            Rectangle client;
            var origin=Point.Empty;
            const int visible=0x10000000,child=0x40000000;
            if (thread==0 || pid!=DesktopNative.GetCurrentProcessId() ||
                DesktopNative.GetThreadDesktop(thread)!=DesktopNative.GetThreadDesktop(DesktopNative.GetCurrentThreadId()) ||
                (GetWindowLong(handle,-16)&(visible|child))!=visible || IsIconic(handle) ||
                !GetWindowRect(handle,out bounds) || !ReadClient(handle,out client) ||
                !ClientToScreen(handle,ref origin)) return false;
            area=Rectangle.FromLTRB(bounds.Left,bounds.Top,bounds.Right,bounds.Bottom);
            clip=new Rectangle(origin.X-area.X,origin.Y-area.Y,client.Width,client.Height);
            return area.Width>=20 && area.Height>=20 && area.Width<=4096 && area.Height<=4096 &&
                area.Width*area.Height<=2200000 && clip.Width>=20 && clip.Height>=20 &&
                new Rectangle(Point.Empty,area.Size).Contains(clip);
        }

        private static string DrawNative(string desktop,IntPtr handle)
        {
            PrivateStation.VerifyCurrent(desktop);
            Rectangle area,clip,updated,content;
            if (!Layout(handle,out area,out clip)) return null;
            using (var bitmap=new Bitmap(area.Width,area.Height,PixelFormat.Format32bppRgb))
            {
                using (var graphics=Graphics.FromImage(bitmap))
                {
                    graphics.Clear(Color.FromArgb(255,0,251));
                    // WM_PRINT uses whole-window coordinates, even for children.
                    // Do not request PRF_OWNED (other top-level windows). Keep the
                    // DC alive for the entire call. Read() bounds the caller's wait.
                    var dc=graphics.GetHdc();
                    const int nonclient=2,client=4,erase=8,children=16;
                    try { SendMessage(handle,0x317,dc,new IntPtr(nonclient|client|erase|children)); }
                    finally { graphics.ReleaseHdc(dc); }
                }
                if (!Layout(handle,out updated,out content) || area!=updated || clip!=content) return null;
                using (var cropped=bitmap.Clone(clip,PixelFormat.Format32bppRgb))
                    return AgentProtocol.PackPixels(clip.Size,cropped);
            }
        }
    }
}
