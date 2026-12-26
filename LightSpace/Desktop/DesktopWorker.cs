using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace LightSpace
{
    internal static class DesktopWorker
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Guid key;
            uint parent;
            if (args.Length != 3 || !Guid.TryParseExact(args[0], "N", out key) || !UInt32.TryParse(args[1], out parent) ||
                (args[2] != "capture" && args[2] != "note"))
                return 2;
            bool capture = args[2] == "capture";
            try
            {
                DesktopNative.VerifyDesktop(DesktopNative.DesktopName(key));
                DesktopNative.SetProcessDPIAware();
                using (var pipe = new NamedPipeClientStream(".", DesktopNative.PipeName(key, capture), PipeDirection.InOut,
                                                             PipeOptions.None, TokenImpersonationLevel.Identification))
                {
                    pipe.Connect(4000);
                    uint server;
                    if (!DesktopNative.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out server) || server != parent)
                        return 3;
                    if (capture) return ServeFrames(pipe);
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                    using (var form = new NoteForm())
                    {
                        form.Shown += delegate
                        {
                            long hwnd = form.Handle.ToInt64();
                            var listener = new Thread(new ThreadStart(delegate { Serve(pipe, form, hwnd, key); }));
                            listener.IsBackground = true;
                            listener.Start();
                        };
                        Application.Run(form);
                    }
                }
                return 0;
            }
            catch (Exception) { return 1; }
        }

        private static void VerifyWindow(IntPtr handle, uint pid, uint tid)
        {
            uint owner;
            if (handle == IntPtr.Zero || tid == 0 || DesktopNative.GetWindowThreadProcessId(handle, out owner) != tid || owner != pid)
                throw new InvalidOperationException("便笺窗口已关闭。");
        }

        private static int ServeFrames(Stream pipe)
        {
            using (var reader = new BinaryReader(pipe, DesktopNative.Utf8, true))
            using (var writer = new BinaryWriter(pipe, DesktopNative.Utf8, true))
            using (var bitmap = new Bitmap(DesktopNative.Width, DesktopNative.Height, PixelFormat.Format32bppRgb))
            {
                // Bind this reader once. Subsequent requests supply only an expected frame digest.
                var hwnd = new IntPtr(reader.ReadInt64());
                uint pid = reader.ReadUInt32(), tid = reader.ReadUInt32();
                VerifyWindow(hwnd, pid, tid);
                while (true)
                {
                    byte[] expected = reader.ReadBytes(DesktopNative.DigestLength);
                    if (expected.Length != DesktopNative.DigestLength) return 0;
                    byte[] frame = null;
                    for (int attempt = 0; attempt < 6; attempt++)
                    {
                        VerifyWindow(hwnd, pid, tid);
                        bool drawn;
                        using (var graphics = Graphics.FromImage(bitmap))
                        {
                            graphics.Clear(Color.Black);
                            IntPtr dc = graphics.GetHdc();
                            try { drawn = DesktopNative.PrintWindow(hwnd, dc, attempt < 3 ? 2u : 0u); }
                            finally { graphics.ReleaseHdc(dc); }
                        }
                        VerifyWindow(hwnd, pid, tid);
                        if (drawn)
                        {
                            byte[] pixels = DesktopNative.ReadPixels(bitmap);
                            if (DesktopNative.Digest(pixels).SequenceEqual(expected)) { frame = pixels; break; }
                        }
                        if (attempt < 5) Thread.Sleep(25);
                    }
                    writer.Write(frame != null);
                    if (frame != null) writer.Write(frame);
                    writer.Flush();
                }
            }
        }

        private static void Serve(Stream pipe, NoteForm form, long hwnd, Guid key)
        {
            try
            {
                using (var reader = new BinaryReader(pipe, DesktopNative.Utf8, true))
                using (var writer = new BinaryWriter(pipe, DesktopNative.Utf8, true))
                {
                    writer.Write(hwnd);
                    while (true)
                    {
                        writer.Write(form.Page);
                        writer.Write(form.PageCount);
                        writer.Write(form.Digest);
                        writer.Flush();
                        byte op = reader.ReadByte();
                        while (op == DesktopNative.ReadSurface)
                        {
                            DesktopNative.VerifyDesktop(DesktopNative.DesktopName(key));
                            var pixels = (byte[])form.Invoke(new Func<byte[]>(delegate
                            {
                                if (!form.IsHandleCreated || form.Handle.ToInt64() != hwnd)
                                    throw new IOException("便笺窗口已失效。");
                                return form.CopySurface();
                            }));
                            writer.Write(pixels);
                            writer.Flush();
                            op = reader.ReadByte();
                        }
                        if (op == DesktopNative.Update)
                        {
                            string title = reader.ReadString(), body = reader.ReadString();
                            form.Invoke(new Action(delegate { form.UpdateNote(title, body); }));
                        }
                        else if (op == DesktopNative.TurnPage)
                        {
                            int page = reader.ReadInt32();
                            form.Invoke(new Action(delegate { form.ShowPage(page); }));
                        }
                        else return;
                    }
                }
            }
            catch (Exception) { /* A lost broker or invalid request ends this short-lived worker. */ }
            finally
            {
                try { form.BeginInvoke(new Action(form.Close)); }
                catch (InvalidOperationException) { }
            }
        }
    }
}
