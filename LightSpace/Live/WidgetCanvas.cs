using System;
using System.Drawing;
using System.Globalization;

namespace LightSpace
{
    internal sealed partial class NativeSurface
    {
        // The desktop-local coordinates and the scene token never leave the
        // agent process. MCP receives only a cropped PNG and a fresh frame ID.
        private sealed class Scene
        {
            internal Rectangle Area;
            internal string Token;
            internal bool Same(Scene other)
            {
                return other!=null && Area==other.Area && Token==other.Token;
            }
        }

        internal static Bitmap ParseScene(string response, Size frame, out Rectangle area, out string token)
        {
            var fields=response.Split(new[]{'|'},7);
            if (fields.Length!=7 || fields[0]!="LSC1" || !LiveCommon.IsId(fields[1]))
                throw new LiveFailure("qt_canvas");
            var values=new int[4];
            for (int i=0;i<4;i++)
                if (!Int32.TryParse(fields[i+2],NumberStyles.None,CultureInfo.InvariantCulture,out values[i]) ||
                    values[i]<0 || values[i]>4096) throw new LiveFailure("qt_canvas");
            token=fields[1];
            area=new Rectangle(values[0],values[1],values[2],values[3]);
            if (!AgentProtocol.FitsFrame(frame.Width,frame.Height) || area.Width<20 || area.Height<20 ||
                !new Rectangle(Point.Empty,frame).Contains(area)) throw new LiveFailure("qt_canvas");
            return AgentProtocol.UnpackPixels(area.Size,fields[6]);
        }

        private Bitmap SceneFrame(out Scene scene, out Rect frame, Point? start=null, Point? end=null, Action authorize=null)
        {
            if (!application.QtWidgets || application.Local) throw new LiveFailure("unsupported");
            Check();
            if (!ClientDrawing() || !FrameBounds(out frame)) throw new LiveFailure("qt_canvas");
            Bitmap bmp=null;
            try
            {
                var size=new Size(frame.Right-frame.Left,frame.Bottom-frame.Top);
                var result=ManagedFrames.RequestPixels(desktop,window,true,start,end,authorize);
                scene=new Scene();
                bmp=ParseScene(result,size,out scene.Area,out scene.Token);
                Check();
                Rect after;
                if (!ClientDrawing() || !FrameBounds(out after) || !SameRect(frame,after) ||
                    !Painted(bmp,new Rectangle(Point.Empty,bmp.Size))) throw new LiveFailure("qt_canvas");
                var valid=bmp;
                bmp=null;
                return valid;
            }
            catch(LiveFailure ex)
            {
                if (ex.Code=="expired") throw;
                throw new LiveFailure("qt_canvas");
            }
            catch(Exception) { throw new LiveFailure("qt_canvas"); }
            finally { if (bmp!=null) bmp.Dispose(); }
        }

        internal Bitmap ReadScene(Action authorize=null)
        {
            Disarm();
            Scene unused;
            Rect bounds;
            return SceneFrame(out unused,out bounds,authorize:authorize);
        }

        private void VerifyWidgets(ActionFrame frame, Point a, Point b,bool next=false)
        {
            if (!application.QtWidgets) return;
            if (!ClientDrawing()) throw new LiveFailure("frame_target");
            var s=frame.Scene;
            string expected=s==null ? frame.WidgetTicket : String.Format(CultureInfo.InvariantCulture,
                "LSC1|{0}|{1}|{2}|{3}|{4}|",s.Token,s.Area.X,s.Area.Y,s.Area.Width,s.Area.Height);
            if (String.IsNullOrEmpty(expected) ||
                ManagedFrames.WidgetHit(desktop,window,application.PrimaryPid,s!=null,a,b,next)!=expected)
                throw new LiveFailure("frame_target");
        }

        private void VerifyPicture(ActionFrame frame,Point start,Point end)
        {
            Scene current=null;
            Rect bounds=frame.Bounds;
            using (var image=frame.Scene==null ? Capture(Confirm) : SceneFrame(out current,out bounds,start,end,Confirm))
            {
                if (frame.Scene!=null && (!SameRect(bounds,frame.Bounds) || !frame.Scene.Same(current)))
                    throw new LiveFailure("frame_target");
                if (!System.Linq.Enumerable.SequenceEqual(HashImage(image),frame.Pixels)) throw new LiveFailure("frame_pixels");
            }
        }
    }
}
