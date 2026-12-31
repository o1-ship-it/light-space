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
                            if (size.Width < 20 || size.Height < 20 ||
                                !AgentProtocol.FitsFrame(size.Width,size.Height)) return null;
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
                    !AgentProtocol.FitsFrame(client.Width,client.Height)) return null;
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

        internal static Bitmap Read(string desktop, IntPtr hwnd, Size size,Action authorize=null)
        {
            try { return AgentProtocol.UnpackPixels(size,RequestPixels(desktop,hwnd,false,authorize:authorize)); }
            catch (LiveFailure) { throw; }
            catch (Exception) { throw new LiveFailure("pixels"); }
        }

        internal static string RequestPixels(string desktop, IntPtr hwnd, bool canvas,Point? start=null,Point? end=null,Action authorize=null)
        {
            var format=System.Globalization.CultureInfo.InvariantCulture;
            string request=(canvas ? "canvas:" : "") + hwnd.ToInt64().ToString(format);
            if (start.HasValue || end.HasValue)
            {
                if (!canvas || !start.HasValue || !end.HasValue) throw new LiveFailure("pixels");
                request+=String.Format(format,":{0}:{1}:{2}:{3}",start.Value.X,start.Value.Y,end.Value.X,end.Value.Y);
            }
            return Exchange(desktop,hwnd,0,Wire.MaxReply,delegate {
                if (authorize!=null) authorize();
                return request;
            },"pixels");
        }

        internal static bool WidgetReady(string desktop,IntPtr hwnd,uint primary,int major)
        {
            if (primary==0 || (major!=5 && major!=6)) return false;
            try
            {
                // No implicit screen read just to determine availability.
                return Exchange(desktop,hwnd,primary,16,delegate { return "hello"; },"qt_connect")==
                    (major==5 ? "LSW1:5" : "LSW1:6");
            }
            catch (LiveFailure) { return false; }
        }

        internal static bool WidgetModal(string desktop,IntPtr hwnd,uint primary)
        {
            return primary!=0 && Exchange(desktop,hwnd,primary,12,delegate {
                return "modal:"+hwnd.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
            },"point")=="active";
        }

        internal static string WidgetHit(string desktop,IntPtr hwnd,uint primary,bool canvas,Point? start=null,Point? end=null,bool next=false)
        {
            if (primary==0 || start.HasValue!=end.HasValue || !start.HasValue && canvas)
                throw new LiveFailure("frame_target");
            var format=System.Globalization.CultureInfo.InvariantCulture;
            string request=(!start.HasValue ? "pin:" : canvas ? next ? "trace:" : "track:" :
                next ? "follow:" : "hit:")+hwnd.ToInt64().ToString(format);
            if (start.HasValue) request+=String.Format(format,":{0}:{1}:{2}:{3}",
                start.Value.X,start.Value.Y,end.Value.X,end.Value.Y);
            return Exchange(desktop,hwnd,primary,96,delegate { return request; },"frame_target");
        }

        internal static string WidgetKey(string desktop,IntPtr hwnd,uint primary,string ticket=null,
            string key=null,string value=null,Action confirm=null)
        {
            if (primary==0 || ticket==null && (key!=null || value!=null || confirm!=null) ||
                ticket!=null && (!LiveCommon.IsId(ticket) || confirm==null || !Operation.ValidAppKey(key,value)))
                throw new LiveFailure("key_target");
            var format=System.Globalization.CultureInfo.InvariantCulture;
            return Exchange(desktop,hwnd,primary,262144,delegate {
                if (ticket==null) return "keys:"+hwnd.ToInt64().ToString(format);
                var encoded=Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(value));
                int now=Environment.TickCount;
                confirm();
                if (unchecked((uint)(Environment.TickCount-now))>200) throw new LiveFailure("key_target");
                return "edit:"+ticket+":"+unchecked((uint)now).ToString(format)+":"+key+":"+encoded;
            },ticket==null ? "key_target" : "result",ticket,confirm,"key_target",ticket==null ? 48 : 8120);
        }

        internal static string PinWidgetButtons(string desktop,IntPtr hwnd,uint primary)
        {
            if (primary==0) return null;
            try
            {
                string pin=Exchange(desktop,hwnd,primary,32,()=>"tools:"+hwnd.ToInt64().ToString(
                    System.Globalization.CultureInfo.InvariantCulture),"point");
                return LiveCommon.IsId(pin) ? pin : null;
            }
            catch (LiveFailure) { return null; }
        }

        internal static string WidgetButton(string desktop,IntPtr hwnd,uint primary,Point point,
            string ticket=null,Action confirm=null)
        {
            if (primary==0 || ticket==null && confirm!=null ||
                ticket!=null && (confirm==null || !LiveCommon.IsId(ticket))) throw new LiveFailure("point");
            var format=System.Globalization.CultureInfo.InvariantCulture;
            return Exchange(desktop,hwnd,primary,2048,delegate {
                if (ticket==null) return String.Format(format,"tool:{0}:{1}:{2}",hwnd.ToInt64(),point.X,point.Y);
                int now=Environment.TickCount;
                confirm();
                if (unchecked((uint)(Environment.TickCount-now))>200) throw new LiveFailure("stale");
                return "tap:"+ticket+":"+unchecked((uint)now).ToString(format);
            },ticket==null ? "point" : "result",ticket,confirm,"stale");
        }

        internal static string WidgetPage(string desktop,IntPtr hwnd,uint primary,string ticket,Action confirm)
        {
            if (primary==0 || ticket==null && confirm!=null ||
                ticket!=null && (confirm==null || !LiveCommon.IsId(ticket))) throw new LiveFailure("stale");
            return Exchange(desktop,hwnd,primary,65536,delegate {
                var format=System.Globalization.CultureInfo.InvariantCulture;
                if (ticket==null) return "pages:"+hwnd.ToInt64().ToString(format);
                int now=Environment.TickCount;
                confirm();
                if (unchecked((uint)(Environment.TickCount-now))>200) throw new LiveFailure("stale");
                return "tab:"+ticket+":"+unchecked((uint)now).ToString(format);
            },ticket==null ? "stale" : "result",ticket,confirm,"stale");
        }

        internal static string WidgetMenu(string desktop,IntPtr hwnd,uint primary,string ticket,Action confirm)
        {
            if (primary==0 || ticket==null && confirm!=null ||
                ticket!=null && (confirm==null || !LiveCommon.IsId(ticket))) throw new LiveFailure("menu");
            return Exchange(desktop,hwnd,primary,262144,delegate {
                var format=System.Globalization.CultureInfo.InvariantCulture;
                if (ticket==null) return "menus:"+hwnd.ToInt64().ToString(format);
                // Validate after the connection and server PID check, immediately
                // before delivery. The application rejects a delayed message.
                int now=Environment.TickCount;
                confirm();
                if (unchecked((uint)(Environment.TickCount-now))>200) throw new LiveFailure("menu");
                return "run:"+ticket+":"+unchecked((uint)now).ToString(format);
            },ticket==null ? "menu" : "result",ticket,confirm);
        }

        private static string Exchange(string desktop,IntPtr hwnd,uint primary,int capacity,Func<string> request,string failure,
            string command=null, Action authorize=null, string invalid="menu", int requestLimit=48)
        {
            PrivateStation.VerifyCurrent(desktop);
            uint pid;
            if (DesktopNative.GetWindowThreadProcessId(hwnd,out pid)==0 || pid==0 || (primary!=0 && primary!=pid))
                throw new LiveFailure(failure);
            try
            {
                using (var pipe = new NamedPipeClientStream(".",Pipe(desktop,pid),PipeDirection.InOut,
                    PipeOptions.Asynchronous,TokenImpersonationLevel.Identification))
                using (var timer = new System.Threading.Timer(delegate { pipe.Dispose(); },null,2600,Timeout.Infinite))
                {
                    pipe.Connect(650);
                    uint server;
                    if (!DesktopNative.GetNamedPipeServerProcessId(pipe.SafePipeHandle,out server) || server != pid)
                        throw new LiveFailure(failure);
                    Wire.Write(pipe,request(),requestLimit);
                    var reply=Wire.Read(pipe,capacity);
                    if (command==null || reply=="stale") return reply;
                    if (reply!="ready:"+command || authorize==null) throw new LiveFailure(invalid);
                    int started=Environment.TickCount;
                    authorize();
                    if (unchecked((uint)(Environment.TickCount-started))>200 ||
                        !DesktopNative.GetNamedPipeServerProcessId(pipe.SafePipeHandle,out server) || server!=pid)
                        throw new LiveFailure(invalid);
                    Wire.Write(pipe,"go:"+command+":"+unchecked((uint)started).ToString(
                        System.Globalization.CultureInfo.InvariantCulture),48);
                    return Wire.Read(pipe,48);
                }
            }
            catch (LiveFailure) { throw; }
            catch (Exception) { throw new LiveFailure(failure); }
        }
    }
}
