using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;

namespace LightSpace
{
    internal sealed partial class NativeSurface
    {
        // A ticket always refers to a particular capture. A preview refresh never
        // renews it. Consume the ticket even when revalidation or delivery fails.
        private sealed class ActionFrame
        {
            internal readonly string Id = Guid.NewGuid().ToString("N");
            internal readonly Stopwatch Age = Stopwatch.StartNew();
            internal IntPtr Window;
            internal Rect Bounds;
            internal byte[] Pixels;
            internal Scene Scene;
            internal string WidgetTicket;
            internal FrameRoute Native;
        }
        private ActionFrame armed;
        private void Disarm()
        {
            var frame=armed;
            armed=null;
            if (frame!=null) ReleaseRoute(frame.Native);
        }

        [DllImport("user32.dll", CharSet=CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(IntPtr h, uint message, IntPtr wp, IntPtr lp,
            uint flags, uint ms, out IntPtr result);

        private static bool SameRect(Rect a, Rect b)
        {
            return a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;
        }

        private static bool Contains(Rect r, Point p)
        {
            return p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;
        }

        private static byte[] HashImage(Bitmap bitmap)
        {
            return AgentProtocol.PixelDigest(bitmap);
        }

        internal Bitmap PrepareFrame(out string id,bool canvasOnly=false,Action authorize=null)
        {
            Disarm();
            if (!canvas || readOnly) throw new LiveFailure("scope");
            Check();
            Scene scene=null;
            Rect captured=new Rect();
            string widgetTicket=null;
            if (!canvasOnly && application.QtWidgets)
            {
                if (!ClientDrawing()) throw new LiveFailure("frame_target");
                widgetTicket=ManagedFrames.WidgetHit(desktop,window,application.PrimaryPid,false);
                if (!LiveCommon.IsId(widgetTicket)) throw new LiveFailure("frame_target");
            }
            var pending=new ActionFrame {Window=window,WidgetTicket=widgetTicket,
                Native=application.QtWidgets ? null : new FrameRoute()};
            Bitmap picture=null;
            try
            {
                CheckFrameRoute(pending.Native,true);
                picture=canvasOnly ? SceneFrame(out scene,out captured,authorize:authorize) : Capture(authorize);
                CheckFrameRoute(pending.Native);
                Rect bounds;
                if (!FrameBounds(out bounds) || (canvasOnly ? !SameRect(captured,bounds) :
                    picture.Width!=bounds.Right-bounds.Left || picture.Height!=bounds.Bottom-bounds.Top))
                    throw new LiveFailure("frame_changed");
                pending.Bounds=bounds;
                pending.Pixels=HashImage(picture);
                pending.Scene=scene;
                armed=pending;
                id = armed.Id;
                return picture;
            }
            catch
            {
                ReleaseRoute(pending.Native);
                if (picture!=null) picture.Dispose();
                throw;
            }
        }

        // Resolve only descendants of the bound top-level window. APIs such as
        // WindowFromPoint or the foreground window would target the input desktop.
        private IntPtr Hit(Point p, out Point local)
        {
            IntPtr current = window;
            for (int depth = 0; depth < 24; depth++)
            {
                Rect client;
                var origin = new Point();
                if (!Own(current) || !VisibleInTask(current) || !IsWindowEnabled(current) || IsIconic(current) ||
                    current != window && !IsChild(window,current) || !GetClientRect(current,out client) ||
                    !ClientToScreen(current,ref origin)) throw new LiveFailure("point");
                local = new Point(p.X-origin.X,p.Y-origin.Y);
                if (!Contains(client,local) || local.X > 32767 || local.Y > 32767) throw new LiveFailure("point");
                string type = ClassOf(current);
                if (String.IsNullOrEmpty(type) || Edit(type) ||
                    type.IndexOf("password",StringComparison.OrdinalIgnoreCase) >= 0) throw new LiveFailure("point");
                IntPtr child = GetWindow(current,5); // GW_CHILD, top of this parent's Z order.
                for (int i = 0; child != IntPtr.Zero; i++,child = GetWindow(child,2))
                {
                    Rect rect;
                    if (i >= 600 || GetAncestor(child,1) != current) throw new LiveFailure("point");
                    if (!VisibleInTask(child)) continue;
                    if (!GetWindowRect(child,out rect)) throw new LiveFailure("point");
                    if (Contains(rect,p)) break;
                }
                if (child == IntPtr.Zero) return current;
                current = child;
            }
            throw new LiveFailure("point");
        }

        private bool StillBound(IntPtr control, Rect bounds)
        {
            Rect actual;
            return Valid && Tagged(window) && !IsIconic(window) && IsWindowEnabled(window) &&
                Tagged(control) && (control == window || IsChild(window,control)) &&
                VisibleInTask(control) && IsWindowEnabled(control) &&
                GetWindowRect(control,out actual) && SameRect(actual,bounds);
        }

        [DllImport("user32.dll", EntryPoint="GetClassLongW")]
        private static extern uint ClassLong(IntPtr hwnd,int index);

        // These messages go only to the revalidated descendant in this job.
        // Wheel messages carry signed screen coordinates on the task desktop,
        // other mouse messages carry client coordinates on the hit control.
        private static bool SendPoint(IntPtr control, uint command, int flags, Point p)
        {
            IntPtr result;
            int pos = (p.Y << 16) | (p.X & 0xffff);
            return SendMessageTimeout(control,command,new IntPtr(flags),new IntPtr(pos),
                0x23,450,out result) != IntPtr.Zero;
        }

        [DllImport("user32.dll")]
        private static extern uint GetDoubleClickTime();

        // Qt on Windows turns WM_*DBLCLK back into a press and recognizes
        // double clicks from the previous press timestamp. Separate commands
        // before the grant/target checks, never between those checks and down.
        private readonly Stopwatch lastQtStroke=new Stopwatch();
        private bool QtWindow { get { return application.QtWidgets || ClassOf(window).StartsWith("Qt",StringComparison.Ordinal); } }
        private void SeparateQtStrokes()
        {
            if (!lastQtStroke.IsRunning || !QtWindow) return;
            long delay=GetDoubleClickTime()+25L-lastQtStroke.ElapsedMilliseconds;
            if (delay>5025) throw new LiveFailure("point");
            if (delay>0) System.Threading.Thread.Sleep((int)delay);
        }

        private void ButtonStroke(IntPtr control, Rect rect, uint down, Point a, Point b, Action follow=null)
        {
            bool right=down==0x204;
            Point last=a;
            bool delivered=false;
            try
            {
                bool sent=SendPoint(control,down,right ? 2 : 1,a);
                lastQtStroke.Restart();
                if (!sent) throw new LiveFailure("result");
                if (a!=b)
                    for (int step=1; step<=8; step++)
                    {
                        ConfirmNextStep();
                        if (follow!=null) follow();
                        if (!StillBound(control,rect)) throw new LiveFailure("partial");
                        last = new Point(a.X+(b.X-a.X)*step/8,a.Y+(b.Y-a.Y)*step/8);
                        if (!SendPoint(control,0x200,1,last)) throw new LiveFailure("result");
                    }
            }
            finally
            {
                // Even on timeout, release only on the same tagged target.
                delivered = StillBound(control,rect) && SendPoint(control,right ? 0x205u : 0x202u,0,last);
            }
            if (!delivered) throw new LiveFailure("result");
        }

        internal void Gesture(string ticket, string kind, int x, int y, int toX, int toY)
        {
            var frame = armed;
            armed=null;
            try { DispatchGesture(frame,ticket,kind,x,y,toX,toY); }
            finally { if (frame!=null) ReleaseRoute(frame.Native); }
        }

        private void DispatchGesture(ActionFrame frame,string ticket,string kind,int x,int y,int toX,int toY)
        {
            if (!canvas || readOnly) throw new LiveFailure("scope");
            Check();
            if (frame == null || frame.Window != window || frame.Id != ticket || frame.Age.ElapsedMilliseconds > 60000)
                throw new LiveFailure("frame_changed");
            if (!Operation.ValidGesture(kind,x==toX && y==toY)) throw new LiveFailure("point");
            Rect bounds;
            if (!FrameBounds(out bounds) || !SameRect(bounds,frame.Bounds)) throw new LiveFailure("frame_bounds");
            var origin = new Point(bounds.Left,bounds.Top);
            if (frame.Scene!=null)
            {
                var area=frame.Scene.Area;
                if (kind=="drag_across" || !new Rectangle(Point.Empty,area.Size).Contains(x,y) ||
                    !new Rectangle(Point.Empty,area.Size).Contains(toX,toY)) throw new LiveFailure("point");
                origin.Offset(area.Location);
            }
            var start = new Point(origin.X+x,origin.Y+y);
            var end = new Point(origin.X+toX,origin.Y+toY);
            if (!Contains(bounds,start) || !Contains(bounds,end)) throw new LiveFailure("point");
            Clear();
            if (kind!="move" && !kind.StartsWith("wheel_",StringComparison.Ordinal)) SeparateQtStrokes();
            CheckFrameRoute(frame.Native);
            if (kind=="drag_across")
            {
                DragAcross(frame,start,end);
                return;
            }
            Point a,b;
            var control = Hit(start,out a);
            Rect rect;
            if (control != Hit(end,out b) || !GetWindowRect(control,out rect) || !Tag(control))
                throw new LiveFailure("point");

            var route = kind != "drag" ? new[] { start } : Enumerable.Range(0,9).Select(i =>
                new Point(start.X+(end.X-start.X)*i/8,start.Y+(end.Y-start.Y)*i/8)).ToArray();
            var startPixel=new Point(x,y);
            var endPixel=new Point(toX,toY);
            CheckLogicalTarget(control,route);
            VerifyWidgets(frame,startPixel,endPixel);
            VerifyPicture(frame,startPixel,endPixel);
            Rect after;
            Point check;
            foreach(var point in route)
                if (Hit(point,out check)!=control) throw new LiveFailure("point");
            if (frame.Age.ElapsedMilliseconds > 60000 || !FrameBounds(out after) || !SameRect(after,bounds) ||
                Hit(start,out check) != control || check != a || Hit(end,out check) != control || check != b ||
                !StillBound(control,rect)) throw new LiveFailure("frame_target");
            bool wheel=kind.StartsWith("wheel_",StringComparison.Ordinal);
            if (wheel && (start.X<short.MinValue || start.X>short.MaxValue ||
                          start.Y<short.MinValue || start.Y>short.MaxValue)) throw new LiveFailure("point");
            // A non-CS_DBLCLKS window would receive only a single click.
            // Refuse before the first down rather than guess at its semantics.
            if (kind=="double_click" && (ClassLong(control,-26)&8)==0) throw new LiveFailure("unsupported");
            // Approval may run arbitrary asynchronous work. The next step
            // must still point at the same logical recipient, including
            // widgets and scenes which do not have a separate HWND.
            Action<bool> validate=delegate(bool next) {
                var elapsed=Stopwatch.StartNew();
                if (application.QtWidgets)
                {
                    bool modal=ManagedFrames.WidgetModal(desktop,window,application.PrimaryPid);
                    foreach (var point in route) EnsureUncovered(window,point,modal);
                    VerifyWidgets(frame,startPixel,endPixel,next);
                }
                else
                {
                    CheckLogicalTarget(control,route);
                    CheckFrameRoute(frame.Native);
                }
                Rect actual;
                Point local;
                if (frame.Age.ElapsedMilliseconds>60000 || !FrameBounds(out actual) || !SameRect(actual,bounds))
                    throw new LiveFailure("frame_target");
                foreach (var point in route)
                    if (Hit(point,out local)!=control || local.X!=a.X+point.X-start.X ||
                        local.Y!=a.Y+point.Y-start.Y) throw new LiveFailure("frame_target");
                if (!StillBound(control,rect) || elapsed.ElapsedMilliseconds>200) throw new LiveFailure("frame_target");
            };
            Action continueStroke=delegate {
                try { validate(true); }
                catch (LiveFailure) { throw new LiveFailure("partial"); }
            };
            Confirm();
            validate(false);
            if (application.QtWidgets)
            {
                // Compare pixels after the first approval, then renew the grant
                // and re-check object identity after the slow render.
                VerifyPicture(frame,startPixel,endPixel);
                Confirm();
                validate(false);
            }
            if (wheel)
            {
                uint message=kind=="wheel_left" || kind=="wheel_right" ? 0x20eu : 0x20au;
                int delta=kind=="wheel_up" || kind=="wheel_right" ? 120 : -120;
                if (!SendPoint(control,message,delta<<16,start)) throw new LiveFailure("result");
            }
            else if (kind=="move")
            {
                if (!SendPoint(control,0x200,0,a)) throw new LiveFailure("result");
            }
            else
            {
                ButtonStroke(control,rect,kind=="right_click" ? 0x204u : 0x201u,a,b,continueStroke);
                if (kind=="double_click")
                {
                    ConfirmNextStep();
                    continueStroke();
                    if (QtWindow && lastQtStroke.ElapsedMilliseconds>=GetDoubleClickTime())
                        throw new LiveFailure("partial");
                    ButtonStroke(control,rect,0x203,a,a);
                }
            }
        }
    }
}
