#if PRIVATE_GRAPHICS_TEST
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // Used IN PLACE OF the production AgentService only in an isolated probe
    // build. No client-selected path, PID or HWND and no saved user pixels.
    internal static class AgentService
    {
        private delegate bool Visit(IntPtr window, IntPtr state);
        [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, Visit visit, IntPtr state);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, Visit visit, IntPtr state);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder value, int count);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr w, string value, uint flags, uint ms, out IntPtr result);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr w, StringBuilder value, uint flags, uint ms, out IntPtr result);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out RectangleBounds bounds);
        [StructLayout(LayoutKind.Sequential)] private struct RectangleBounds { internal int X, Y, Right, Bottom; }

        private static string Class(IntPtr hwnd)
        {
            var value = new StringBuilder(256);
            return GetClassName(hwnd, value, value.Capacity) > 0 ? value.ToString() : "";
        }

        private static bool Owned(DesktopNative.Child app, IntPtr hwnd)
        {
            uint pid;
            return DesktopNative.WaitForSingleObject(app.process, 0) == 258 && hwnd != IntPtr.Zero &&
                DesktopNative.GetWindowThreadProcessId(hwnd, out pid) == app.tid && pid == app.pid;
        }

        private static void Verify(string station, DesktopNative.Child app, IntPtr hwnd)
        {
            PrivateStation.VerifyCurrent(station);
            if (!Owned(app, hwnd)) throw new InvalidDataException("Probe window expired");
        }

        private static bool MockEdit(DesktopNative.Child app, IntPtr parent, string station)
        {
            IntPtr edit = IntPtr.Zero;
            EnumChildWindows(parent, delegate(IntPtr h, IntPtr ignored) {
                if (Owned(app, h) && Class(h).Equals("RICHEDIT50W",StringComparison.OrdinalIgnoreCase)) edit = h;
                return edit == IntPtr.Zero;
            }, IntPtr.Zero);
            if (edit == IntPtr.Zero) return false;
            Verify(station, app, edit);
            const string sample = "LightSpace-合成样本";
            IntPtr result;
            if (SendMessageTimeout(edit,12,IntPtr.Zero,sample,0x23,900,out result) == IntPtr.Zero || result == IntPtr.Zero)
                return false;
            var text = new StringBuilder(64);
            Verify(station, app, edit);
            return SendMessageTimeout(edit,13,new IntPtr(text.Capacity),text,0x23,900,out result) != IntPtr.Zero &&
                text.ToString() == sample;
        }

        private static int Colors(Bitmap image, int marker)
        {
            var values = new HashSet<int>();
            for (int y = 0; y < image.Height; y += 4)
            for (int x = 0; x < image.Width; x += 4)
            {
                int rgb = image.GetPixel(x,y).ToArgb() & 0xffffff;
                if (rgb != marker) values.Add(rgb);
            }
            return values.Count;
        }

        private static string Measure(bool map, string station)
        {
            PrivateStation.VerifyCurrent(station);
            string exe = Path.Combine(Environment.SystemDirectory, map ? "charmap.exe" : "fontview.exe");
            if (ApplicationChannel.Running(exe)) throw new InvalidOperationException("Sample already running.");
            string args = map ? "" : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Fonts\arial.ttf");
            var group = DesktopNative.NewJob(true);
            DesktopNative.Child app = new DesktopNative.Child();
            try
            {
                app = DesktopNative.LaunchChild(group, exe, args, station, Path.GetTempPath(), null);
                IntPtr target = IntPtr.Zero;
                var clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 5000 && target == IntPtr.Zero)
                {
                    PrivateStation.VerifyCurrent(station);
                    EnumThreadWindows(app.tid, delegate(IntPtr hwnd, IntPtr ignored)
                    {
                        if (Owned(app,hwnd) && Class(hwnd) == (map ? "#32770" : "FontViewWClass")) target = hwnd;
                        return target == IntPtr.Zero;
                    }, IntPtr.Zero);
                    if (target == IntPtr.Zero) Thread.Sleep(50);
                }
                Thread.Sleep(600);
                Verify(station,app,target);
                var summary = new StringBuilder("visible=" + IsWindowVisible(target));
                if (map) summary.Append(" mock edit/read=" + MockEdit(app,target,station));
                RectangleBounds r;
                if (!GetWindowRect(target, out r)) throw new InvalidDataException();
                int width = r.Right - r.X, height = r.Bottom - r.Y;
                if (width <= 0 || height <= 0 || (long)width * height > 2400000) throw new InvalidDataException();
                foreach (uint flag in new uint[] { 2, 0, 3, 1 })
                using (var pixels = new Bitmap(width,height,PixelFormat.Format32bppRgb))
                {
                    const int marker = 0xe600e4;
                    bool ok;
                    using (var draw = Graphics.FromImage(pixels))
                    {
                        draw.Clear(Color.FromArgb(230,0,228));
                        Verify(station,app,target);
                        var dc = draw.GetHdc();
                        try { ok = DesktopNative.PrintWindow(target,dc,flag); }
                        finally { draw.ReleaseHdc(dc); }
                    }
                    Verify(station,app,target);
                    summary.Append(" PrintWindow(" + flag + ")=" + ok + " colorsExcludingMarker=" + Colors(pixels,marker));
                }
#if GRAPHICS_CAPTURE
                Verify(station,app,target);
                try
                {
                    using (var frame = QuickCapture.GraphicsWindow.Take(target))
                        summary.Append(" WGC colors=" + Colors(frame,-1));
                }
                catch (Exception ex) { summary.Append(" WGC unavailable 0x" + ex.HResult.ToString("X8")); }
#else
                summary.Append(" WGC skipped (SDK missing)");
#endif
                Verify(station,app,target);
                return summary.ToString();
            }
            finally
            {
                if (app.process != IntPtr.Zero) DesktopNative.CloseHandle(app.process);
                LiveCommon.Stop(group);
            }
        }

        internal static void Run(Stream pipe, string desktop)
        {
            var message = Wire.Decode(Wire.Read(pipe, 256));
            AgentProtocol.Keys(message,"fixture");
            string name = (string)message["fixture"];
            if (name != "charmap" && name != "fontview") throw new InvalidDataException();
            var summary = Measure(name == "charmap",desktop);
            Wire.Write(pipe, Wire.Encode(new { summary }),4096);
            try { Wire.Read(pipe,16); } catch (IOException) { }
        }

        private static int Main(string[] args)
        {
            if (args.Length != 0) return 2;
            try
            {
                foreach (string name in new[] { "charmap", "fontview" })
                {
                    using (var channel = new AgentChannel(CancellationToken.None))
                    {
                        var answer = channel.Call(new Map {{"fixture", name}}, CancellationToken.None);
                        Console.WriteLine("OBSERVED {0} {1}", name, answer["summary"]);
                    }
                }
                Console.WriteLine("Completed. Exit status indicates test execution only, not capture support.");
                return 0;
            }
            catch (Exception ex) { Console.WriteLine("Inconclusive: " + ex.GetType().Name); return 1; }
        }
    }
}
#endif
