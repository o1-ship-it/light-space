using System;
using System.Collections.Generic;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal sealed partial class NativeSurface
    {
        // Geometry is supplementary metadata about the controls already exposed
        // by Inspect, never a bitmap, a hit-test capability or a new action.
        // Only full, window-relative rectangles are returned. Repeated option
        // rows can share one container. Off-window and unknown boxes are omitted.
        private void DescribeLayout(Map result,List<Map> rows)
        {
            Rect frame, check;
            if (readOnly || rows.Count==0 || !FrameBounds(out frame)) return;
            long w=(long)frame.Right-frame.Left,h=(long)frame.Bottom-frame.Top;
            if (w<1 || h<1 || w>65536 || h>65536) return;
            var regions=new List<Map>();
            for (int i=0;i<rows.Count;i++)
            {
                Element e;
                if (!controls.TryGetValue((string)rows[i]["control_id"],out e)) continue;
                Rect box;
                if (e.PageKey!=null) box=e.PageBounds;
                else if (e.Access!=null)
                {
                    var a=e.Access.Bounds;
                    if (a.IsEmpty || !(a.Left>=frame.Left && a.Top>=frame.Top && a.Right<=frame.Right &&
                        a.Bottom<=frame.Bottom && a.Width>0 && a.Height>0)) continue;
                    box=new Rect {Left=(int)Math.Floor(a.Left),Top=(int)Math.Floor(a.Top),
                        Right=(int)Math.Ceiling(a.Right),Bottom=(int)Math.Ceiling(a.Bottom)};
                }
                else
                {
                    if (!Tagged(e.Handle) || !EnabledControl(e.Handle) || !GetWindowRect(e.Handle,out box)) continue;
                    e.ObservedBounds=box;
                }
                if (box.Left<frame.Left || box.Top<frame.Top || box.Right>frame.Right || box.Bottom>frame.Bottom ||
                    box.Right<=box.Left || box.Bottom<=box.Top) continue;
                regions.Add(new Map {{"index",i},{"x",box.Left-frame.Left},{"y",box.Top-frame.Top},
                    {"width",box.Right-box.Left},{"height",box.Bottom-box.Top}});
            }
            Check();
            if (regions.Count!=0 && FrameBounds(out check) && SameRect(frame,check))
                result["layout"]=new Map {{"width",(int)w},{"height",(int)h},{"regions",regions.ToArray()}};
        }

        private static bool SameControlLocation(Element element)
        {
            Rect r;
            return !element.ObservedBounds.HasValue || (GetWindowRect(element.Handle,out r) &&
                SameRect(element.ObservedBounds.Value,r));
        }
    }

    internal sealed partial class RemoteSurface
    {
        internal static void VerifyLayout(Map layout,int count)
        {
            AgentProtocol.Keys(layout,"width","height","regions");
            int width=AgentProtocol.Number(layout["width"],1,65536);
            int height=AgentProtocol.Number(layout["height"],1,65536);
            var boxes=AgentProtocol.Items(layout["regions"],count);
            AgentProtocol.Check(boxes.Length!=0);
            int prior=-1;
            foreach(object box in boxes)
            {
                var r=box as Map;
                AgentProtocol.Keys(r,"index","x","y","width","height");
                prior=AgentProtocol.Number(r["index"],prior+1,count-1);
                int x=AgentProtocol.Number(r["x"],0,width-1);
                int y=AgentProtocol.Number(r["y"],0,height-1);
                AgentProtocol.Number(r["width"],1,width-x);
                AgentProtocol.Number(r["height"],1,height-y);
            }
        }
    }
}
