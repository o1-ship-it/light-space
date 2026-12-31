// Two fixed, independently known images. All pixels stay in the dedicated
// workers. No desktop capture, arbitrary HWNDs, input or third-party content.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal sealed class Marker : NativeWindow
    {
        private const int Width=480, Height=300, Background=0xf9ebd1, Sentinel=0xff00fb;
        private const int First=0x197459, Second=0xba4e1e;
        private int frame;

        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr hwnd, IntPtr area, bool erase);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool UpdateWindow(IntPtr hwnd);

        private Marker()
        {
            CreateHandle(new CreateParams { Caption="LightSpace marker", X=70, Y=75,
                Width=Width, Height=Height, Style=unchecked((int)0x90000000), ExStyle=0x08000080 });
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x14 && m.WParam != IntPtr.Zero)
            {
                using (var g = Graphics.FromHdc(m.WParam))
                using (var brush = new SolidBrush(Color.FromArgb(frame == 0 ? 25 : 186,
                        frame == 0 ? 116 : 78, frame == 0 ? 89 : 30)))
                {
                    g.Clear(Color.FromArgb(249,235,209));
                    g.FillRectangle(brush,frame == 0 ? 305 : 94,frame == 0 ? 115 : 175,72,55);
                    g.Flush(System.Drawing.Drawing2D.FlushIntention.Sync);
                }
                m.Result = new IntPtr(1);
                return;
            }
            base.WndProc(ref m);
        }

        private static void Verify(IntPtr hwnd, uint pid, string label)
        {
            uint owner;
            DesktopNative.VerifyDesktop(label);
            if (hwnd == IntPtr.Zero || pid == 0 ||
                DesktopNative.GetWindowThreadProcessId(hwnd, out owner) == 0 || owner != pid ||
                !IsWindowVisible(hwnd)) throw new InvalidOperationException("Unverified fixture");
        }

        // WM_PRINT is an in-process positive control only. PrintWindow is
        // tested both in the actor and across the authenticated pair.
        private static Map Sample(IntPtr hwnd, uint pid, string label, int index, bool control)
        {
            Verify(hwnd,pid,label);
            using (var image = new Bitmap(Width,Height,PixelFormat.Format32bppRgb))
            {
                bool result = true;
                using (var graphics = Graphics.FromImage(image))
                {
                    graphics.Clear(Color.FromArgb(255,0,251));
                    var dc = graphics.GetHdc();
                    try
                    {
                        if (control)
                        {
                            if (pid != DesktopNative.GetCurrentProcessId()) throw new InvalidOperationException();
                            SendMessage(hwnd,0x317,dc,new IntPtr(30));
                        }
                        else result = DesktopNative.PrintWindow(hwnd,dc,2);
                    }
                    finally { graphics.ReleaseHdc(dc); }
                }
                Verify(hwnd,pid,label);
                return Compare(image,index,result);
            }
        }

        private static Map Compare(Bitmap image, int index, bool result)
        {
            if (image.Width!=Width || image.Height!=Height) throw new InvalidDataException("Geometry mismatch");
            int hits=0, stale=0, blank=0, black=0, wrong=0;
            var data = image.LockBits(new Rectangle(0,0,Width,Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                var row = new int[Width];
                int expected = index == 0 ? First : Second;
                for (int y=0; y<Height; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),row,0,Width);
                    for (int x=0; x<Width; x++)
                    {
                        int color=row[x]&0xffffff;
                        if (color == expected) hits++;
                        if (color == (index == 0 ? Second : First)) stale++;
                        if (color == Sentinel) blank++;
                        if (color == 0) black++;
                        bool mark = index == 0 ? x>=305 && x<377 && y>=115 && y<170 :
                                                  x>=94 && x<166 && y>=175 && y<230;
                        if (color != (mark ? expected : Background)) wrong++;
                    }
                }
            }
            finally { image.UnlockBits(data); }
            return new Map {
                {"frame",index},{"api",result},{"hits",hits},{"previous",stale},{"sentinel",blank},
                {"black",black},{"wrong",wrong},{"exact",result && hits==3960 && wrong==0}
            };
        }

        internal static void Draw(Stream pipe, string label)
        {
            DesktopNative.SetProcessDPIAware();
            var window = new Marker();
            Task<string> waiting = null;
            Exception failure = null;
            try
            {
                using (var timer = new Timer { Interval=120 })
                {
                    timer.Tick += delegate {
                        try
                        {
                            if (waiting != null)
                            {
                                if (!waiting.IsCompleted) return;
                                if (window.frame == 1 && waiting.Result == "finish") { Application.ExitThread(); return; }
                                if (window.frame != 0 || waiting.Result != "change") throw new InvalidDataException();
                                window.frame = 1;
                                if (!InvalidateRect(window.Handle,IntPtr.Zero,true) || !UpdateWindow(window.Handle))
                                    throw new InvalidOperationException("Marker invalidation failed");
                                waiting = null;
                                return;
                            }
                            uint me=DesktopNative.GetCurrentProcessId();
                            var baseline=Sample(window.Handle,me,label,window.frame,true);
                            var self=Sample(window.Handle,me,label,window.frame,false);
                            self["control"]=baseline["exact"];
                            self["hwnd"]=window.Handle.ToInt32();
                            Wire.Write(pipe,Wire.Encode(self),2048);
                            // Keep pumping paints while the other process requests its frame.
                            waiting = Task.Factory.StartNew(delegate { return Wire.Read(pipe,32); });
                        }
                        catch (Exception ex) { failure=ex; Application.ExitThread(); }
                    };
                    timer.Start();
                    Application.Run();
                }
                if (failure != null) throw failure;
            }
            finally { window.DestroyHandle(); }
        }

#if GRAPHICS_CAPTURE
        internal static Map GraphicsSample(IntPtr hwnd, uint target, string label, int index)
        {
            Map result;
            Verify(hwnd,target,label);
            try
            {
                using (var image=QuickCapture.GraphicsWindow.Take(hwnd))
                    result=Compare(image,index,true);
            }
            catch(Exception ex)
            {
                result=new Map { {"error",ex.GetType().Name},{"status",ex.HResult.ToString("X8")},
                    {"phase",QuickCapture.GraphicsWindow.Phase} };
            }
            Verify(hwnd,target,label);
            return result;
        }
#endif

        internal static void Read(Stream pipe, string label, uint target)
        {
            DesktopNative.SetProcessDPIAware();
            if (target == 0 || target == DesktopNative.GetCurrentProcessId()) throw new InvalidDataException();
            IntPtr previous=IntPtr.Zero;
            for (int index=0; index<2; index++)
            {
                var hwnd = new IntPtr(int.Parse(Wire.Read(pipe,32),CultureInfo.InvariantCulture));
                if (index != 0 && hwnd != previous) throw new InvalidDataException();
                var row=Sample(hwnd,target,label,index,false);
#if GRAPHICS_CAPTURE
                row["graphics"]=GraphicsSample(hwnd,target,label,index);
#endif
                Wire.Write(pipe,Wire.Encode(row),2048);
                previous=hwnd;
            }
        }
    }
}
