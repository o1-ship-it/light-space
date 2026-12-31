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

        private static bool CrossesField(Rect r,Point start,Point end)
        {
            double low=0,high=1;
            return CutsAxis(start.X,end.X,r.Left,r.Right,ref low,ref high) &&
                CutsAxis(start.Y,end.Y,r.Top,r.Bottom,ref low,ref high);
        }

        private void CheckDragFields(DragPoint[] steps)
        {
            bool safe=true;
            int count=0;
            EnumChildWindows(window,delegate(IntPtr h, IntPtr value)
            {
                if (++count>600) return safe=false;
                if (!VisibleInTask(h)) return true;
                Rect r;
                if (!GetWindowRect(h,out r)) return safe=false;
                // Rounding each move to integer pixels can bend the actual
                // route away from the original straight segment.
                bool crossed=CrossesField(r,steps[0].Screen,steps[steps.Length-1].Screen);
                for (int i=1;!crossed && i<steps.Length;i++)
                    crossed=CrossesField(r,steps[i-1].Screen,steps[i].Screen);
                if (!crossed) return true;
                string type=ClassOf(h);
                if (!Own(h) || String.IsNullOrEmpty(type) || Edit(type) ||
                    type.IndexOf("password",StringComparison.OrdinalIgnoreCase)>=0) return safe=false;
                return true;
            },IntPtr.Zero);
            if (!safe || count==0) throw new LiveFailure("point");
        }

        // A confirmation crosses process boundaries. Every sampled HWND and
        // the unsampled parts of the line must still be safe when it returns.
        // The pixel hash cannot be reused once the app has started drawing.
        private void RecheckDrag(ActionFrame frame,DragPoint[] steps)
        {
            var watch=Stopwatch.StartNew();
            Rect bounds;
            if (frame.Age.ElapsedMilliseconds>60000 || !FrameBounds(out bounds) ||
                !SameRect(frame.Bounds,bounds) || !steps.All(StillOnRoute)) throw new LiveFailure("frame_target");
            foreach(var group in steps.GroupBy(s=>s.Handle))
            {
                if (watch.ElapsedMilliseconds>200) throw new LiveFailure("frame_target");
                CheckLogicalTarget(group.Key,group.Select(s=>s.Screen).ToArray());
            }
            CheckDragFields(steps);
            CheckFrameRoute(frame.Native);
            if (!steps.All(StillOnRoute) || frame.Age.ElapsedMilliseconds>60000 ||
                !FrameBounds(out bounds) || !SameRect(frame.Bounds,bounds) || watch.ElapsedMilliseconds>200)
                throw new LiveFailure("frame_target");
        }

        private void DragAcross(ActionFrame frame,Point start,Point end)
        {
            // A Qt widget ticket binds a single logical recipient. It does
            // not authorize a transfer to a second widget via native handles.
            if (application.QtWidgets) throw new LiveFailure("unsupported");
            uint owner;
            if (DesktopNative.GetWindowThreadProcessId(window,out owner)==0) throw new LiveFailure("point");
            var steps=new DragPoint[9];
            var watch=Stopwatch.StartNew();
            for (int i=0;i<steps.Length;i++)
                steps[i]=new DragPoint { Screen=new Point(start.X+(end.X-start.X)*i/8,start.Y+(end.Y-start.Y)*i/8) };
            CheckDragFields(steps);
            foreach(var s in steps)
            {
                uint process;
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
            using(var current=Capture(Confirm))
                if (!HashImage(current).SequenceEqual(frame.Pixels)) throw new LiveFailure("frame_pixels");
            CheckDragFields(steps);
            if (!steps.All(StillOnRoute)) throw new LiveFailure("frame_target");
            Confirm();
            RecheckDrag(frame,steps);
            bool up=false;
            Point release=src.Source;
            try
            {
                if (!SendPoint(src.Handle,0x201,1,src.Source)) throw new LiveFailure("result");
                for (int i=1;i<steps.Length;i++)
                {
                    ConfirmNextStep();
                    try { RecheckDrag(frame,steps); }
                    catch (LiveFailure) { throw new LiveFailure("partial"); }
                    if (!SendPoint(src.Handle,0x200,1,steps[i].Source)) throw new LiveFailure("result");
                    if (steps[i].Handle==src.Handle) release=steps[i].Source;
                }
                // An up over the destination is a separate business effect.
                // On a late veto we can still release inside the source.
                ConfirmNextStep();
                try { RecheckDrag(frame,steps); }
                catch (LiveFailure) { throw new LiveFailure("partial"); }
                release=dst.Source;
            }
            finally
            {
                // Even an up sent to the source can commit a drop if its
                // coordinates lie over the destination. On interruption use
                // the last approved source point. This is never a rollback.
                up=StillBound(src.Handle,src.Bounds) && SendPoint(src.Handle,0x202,0,release);
            }
            if (!up) throw new LiveFailure("result");
        }
    }
}
