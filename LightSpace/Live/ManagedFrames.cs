using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace LightSpace
{
    // Optional cooperative rendering. Runs only inside the launched .NET app,
    // never attaches to a running process. The listener accepts one operation:
    // draw this process's live top-level window for the verified task worker.
    internal static partial class ManagedFrames
    {
        private static uint owner;
        internal static uint Owner { get { return owner; } }

        private static string Pipe(string desktop, uint pid)
        {
            return "LightSpace.Form." + desktop.Substring(desktop.Length-32) + "." + pid;
        }

        internal static void Enable(string desktop, uint broker)
        {
            if (broker == 0 || owner != 0) throw new InvalidOperationException();
            PrivateStation.VerifyCurrent(desktop);
            owner = broker;
            var sender = new Thread(() => Listen(desktop,broker));
            sender.IsBackground = true;
            sender.Start();
        }

        private static void Listen(string desktop, uint broker)
        {
            try
            {
                string name = Pipe(desktop, DesktopNative.GetCurrentProcessId());
                string acl = "D:P(A;;GA;;;" + AgentIdentity.Operator.Value + ")";
                while (true)
                using (var pipe = LocalPipe.Listen(name,acl))
                {
                    pipe.WaitForConnection();
                    uint clientPid;
                    if (!DesktopNative.GetNamedPipeClientProcessId(pipe.SafePipeHandle,out clientPid) || clientPid != broker) continue;
                    try
                    {
                        long raw;
                        if (!Int64.TryParse(Wire.Read(pipe,48), out raw) || raw == 0) continue;
                        var handle = new IntPtr(raw);
                        var form = Control.FromHandle(handle) as Form;
                        if (form == null)
                        {
                            string rendered=DrawOther(desktop,handle);
                            if (rendered!=null) Wire.Write(pipe,rendered,Wire.MaxReply);
                            continue;
                        }
                        if (form.IsDisposed || !form.IsHandleCreated) continue;
                        object pixels = form.Invoke((Func<string>)delegate
                        {
                            PrivateStation.VerifyCurrent(desktop);
                            if (form.IsDisposed || !form.IsHandleCreated || form.Handle != handle || !form.TopLevel ||
                                !form.Visible || form.WindowState == FormWindowState.Minimized) return null;
                            var size = form.Size;
                            if (size.Width < 20 || size.Height < 20 || size.Width > 4096 || size.Height > 4096 ||
                                size.Width * size.Height > 2200000) return null;
                            using (var bitmap = new Bitmap(size.Width,size.Height,PixelFormat.Format32bppRgb))
                            {
                                using (var g = Graphics.FromImage(bitmap)) g.Clear(Color.FromArgb(255,0,251));
                                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty,size));
                                if (form.Size != size || form.IsDisposed) return null;
                                var client = form.RectangleToScreen(form.ClientRectangle);
                                client.Offset(-form.Left,-form.Top);
                                if (!new Rectangle(Point.Empty,size).Contains(client)) return null;
                                using (var content = bitmap.Clone(client,PixelFormat.Format32bppRgb))
                                    return AgentProtocol.PackPixels(content.Size,content);
                            }
                        });
                        if (pixels != null) Wire.Write(pipe,(string)pixels,Wire.MaxReply);
                    }
                    catch (Exception) { /* A closed/recreated form never supplies a cached image. */ }
                }
            }
            catch (Exception) { /* The worker reports an unavailable frame. */ }
        }

        // WPF owns a retained visual tree and has a separate rendering API.
        private static string DrawOther(string desktop,IntPtr handle)
        {
            var app=System.Windows.Application.Current;
            if (app==null) return DrawNative(desktop,handle);
            bool native=false;
            string pixels=app.Dispatcher.Invoke(new Func<string>(delegate
            {
                PrivateStation.VerifyCurrent(desktop);
                var target=System.Windows.Interop.HwndSource.FromHwnd(handle);
                if (target==null) { native=true; return null; }
                if (target.IsDisposed || target.Handle!=handle || target.RootVisual==null) return null;
                var root=target.RootVisual as System.Windows.Window;
                if (root==null || !root.IsVisible || root.WindowState==System.Windows.WindowState.Minimized) return null;
                var scale=target.CompositionTarget.TransformToDevice;
                System.Drawing.Rectangle client;
                if (!ReadClient(handle,out client) || client.Width<20 || client.Height<20 ||
                    client.Width>4096 || client.Height>4096 || client.Width*client.Height>2200000) return null;
                var image=new System.Windows.Media.Imaging.RenderTargetBitmap(client.Width,client.Height,
                    96*scale.M11,96*scale.M22,System.Windows.Media.PixelFormats.Pbgra32);
                image.Render(root);
                using(var bitmap=new Bitmap(client.Width,client.Height,PixelFormat.Format32bppRgb))
                {
                    var data=bitmap.LockBits(client,ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
                    try { image.CopyPixels(System.Windows.Int32Rect.Empty,data.Scan0,client.Height*data.Stride,data.Stride); }
                    finally { bitmap.UnlockBits(data); }
                    return AgentProtocol.PackPixels(bitmap.Size,bitmap);
                }
            }));
            return native ? DrawNative(desktop,handle) : pixels;
        }

        // GetClientRect always starts at (0,0), so right and bottom are its dimensions.
        [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="GetClientRect")]
        private static extern bool ReadClient(IntPtr h,out Rectangle r);

        internal static Bitmap Read(string desktop, IntPtr hwnd, Size size)
        {
            PrivateStation.VerifyCurrent(desktop);
            uint pid;
            if (DesktopNative.GetWindowThreadProcessId(hwnd,out pid) == 0 || pid == 0) throw new LiveFailure("pixels");
            try
            {
                using (var pipe = new NamedPipeClientStream(".",Pipe(desktop,pid),PipeDirection.InOut,
                    PipeOptions.Asynchronous,TokenImpersonationLevel.Identification))
                using (var timer = new System.Threading.Timer(delegate { pipe.Dispose(); },null,2600,Timeout.Infinite))
                {
                    pipe.Connect(650);
                    uint server;
                    if (!DesktopNative.GetNamedPipeServerProcessId(pipe.SafePipeHandle,out server) || server != pid)
                        throw new LiveFailure("pixels");
                    Wire.Write(pipe, hwnd.ToInt64().ToString(),48);
                    return AgentProtocol.UnpackPixels(size,Wire.Read(pipe,Wire.MaxReply));
                }
            }
            catch (Exception) { throw new LiveFailure("pixels"); }
        }
    }
}
