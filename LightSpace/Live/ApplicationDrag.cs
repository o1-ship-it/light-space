using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;

namespace LightSpace
{
    internal sealed partial class NativeSurface
    {
        // An application with mouse capture receives moves/up on the original
        // HWND even after the cursor leaves its client area. Preserve that
        // contract without ever taking capture or sending events to siblings.
        // No OLE, shell drag, drop-files payload or physical cursor involved.
        private sealed class DragPoint
        {
            internal Point Screen, Source, Local;
            internal IntPtr Handle;
            internal Rect Bounds;
        }

        private bool StillOnRoute(DragPoint step)
        {
            Point local;
            return StillBound(step.Handle,step.Bounds) && Hit(step.Screen,out local)==step.Handle &&
                local==step.Local;
        }

        // Check the complete segment against visible native editors, including
        // one-pixel controls that may fall between two WM_MOUSEMOVE samples.
        private static bool CutsAxis(double from,double to,int lo,int hi,ref double first,ref double last)
        {
            if (from==to) return from>=lo && from<hi;
            var a=(lo-from)/(to-from);
            var b=(hi-from)/(to-from);
            first=Math.Max(first,Math.Min(a,b));
            last=Math.Min(last,Math.Max(a,b));
            return first<=last;
        }

        private void CheckDragFields(Point start,Point end)
        {
            bool safe=true;
            int count=0;
            EnumChildWindows(window,delegate(IntPtr h, IntPtr value)
            {
                if (++count>600) return safe=false;
                if (!VisibleInTask(h)) return true;
                Rect r;
                if (!GetWindowRect(h,out r)) return safe=false;
                double low=0,high=1;
                if (!CutsAxis(start.X,end.X,r.Left,r.Right,ref low,ref high) ||
                    !CutsAxis(start.Y,end.Y,r.Top,r.Bottom,ref low,ref high)) return true;
                string type=ClassOf(h);
                if (!Own(h) || String.IsNullOrEmpty(type) || Edit(type) ||
                    type.IndexOf("password",StringComparison.OrdinalIgnoreCase)>=0) return safe=false;
                return true;
            },IntPtr.Zero);
            if (!safe || count==0) throw new LiveFailure("point");
        }

        private void DragAcross(ActionFrame frame,Point start,Point end)
        {
            uint owner;
            if (DesktopNative.GetWindowThreadProcessId(window,out owner)==0) throw new LiveFailure("point");
            var steps=new DragPoint[9];
            var watch=Stopwatch.StartNew();
            CheckDragFields(start,end);
            for (int i=0;i<steps.Length;i++)
            {
                uint process;
                var s=steps[i]=new DragPoint { Screen=new Point(start.X+(end.X-start.X)*i/8,start.Y+(end.Y-start.Y)*i/8) };
                s.Handle=Hit(s.Screen,out s.Local);
                if (DesktopNative.GetWindowThreadProcessId(s.Handle,out process)==0 || process!=owner ||
                    !GetWindowRect(s.Handle,out s.Bounds) || !Tag(s.Handle)) throw new LiveFailure("point");
                s.Source=new Point(steps[0].Local.X+s.Screen.X-start.X,steps[0].Local.Y+s.Screen.Y-start.Y);
                if (s.Source.X<short.MinValue || s.Source.X>short.MaxValue ||
                    s.Source.Y<short.MinValue || s.Source.Y>short.MaxValue) throw new LiveFailure("point");
            }
            var src=steps[0];
            var dst=steps[steps.Length-1];
            if (src.Handle==dst.Handle || src.Handle==window || dst.Handle==window) throw new LiveFailure("point");
            foreach(var group in steps.GroupBy(x=>x.Handle))
            {
                if (watch.ElapsedMilliseconds>3000) throw new LiveFailure("point");
                CheckLogicalTarget(group.Key,group.Select(x=>x.Screen).ToArray());
            }
            using(var current=Capture())
                if (!HashImage(current).SequenceEqual(frame.Pixels)) throw new LiveFailure("frame_pixels");
            CheckDragFields(start,end);
            if (!steps.All(StillOnRoute)) throw new LiveFailure("frame_target");
            Confirm();
            Rect bounds;
            if (frame.Age.ElapsedMilliseconds>60000 || !FrameBounds(out bounds) ||
                !SameRect(frame.Bounds,bounds) || !StillOnRoute(src) || !StillOnRoute(dst))
                throw new LiveFailure("frame_target");
            bool up=false;
            Point last=src.Source;
            try
            {
                if (!SendPoint(src.Handle,0x201,1,last)) throw new LiveFailure("result");
                for (int i=1;i<steps.Length;i++)
                {
                    try
                    {
                        ConfirmNextStep();
                        if (!StillBound(src.Handle,src.Bounds) || !StillOnRoute(dst) || !StillOnRoute(steps[i]) ||
                            !FrameBounds(out bounds) || !SameRect(frame.Bounds,bounds)) throw new LiveFailure("partial");
                        last=steps[i].Source;
                        if (!SendPoint(src.Handle,0x200,1,last)) throw new LiveFailure("result");
                    }
                    catch (LiveFailure ex)
                    {
                        if (ex.Code=="point") throw new LiveFailure("partial");
                        throw;
                    }
                }
            }
            finally
            {
                // On revocation release at the last authorised location. Never
                // transfer the gesture to the new HWND now under that point.
                up=StillBound(src.Handle,src.Bounds) && SendPoint(src.Handle,0x202,0,last);
            }
            if (!up) throw new LiveFailure("result");
        }
    }
}
