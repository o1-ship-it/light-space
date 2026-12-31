using System;
using System.Collections.Generic;
using System.Linq;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal sealed partial class NativeSurface
    {
        // Keep the GUI token inside the broker. A client can refer only to a
        // control from the most recent inspection of its selected window.
        private bool AppendQtPages(List<Map> rows)
        {
            int count=rows.Count;
            try
            {
                Rect bounds;
                if (application.Local || !FrameBounds(out bounds)) return false;
                string raw=ManagedFrames.WidgetPage(desktop,window,application.PrimaryPid,null,null);
                if (raw=="[]") return false;
                var reply=Wire.Decode(raw);
                AgentProtocol.Keys(reply,"items");
                var tabs=AgentProtocol.Items(reply["items"],64);
                var keys=new HashSet<string>();
                if (count+tabs.Length>LiveCommon.MaxControls) return false;
                foreach (var item in tabs)
                {
                    var row=item as Map;
                    AgentProtocol.Keys(row,"ticket","label","selected","x","y","w","h");
                    string key=AgentProtocol.Text(row["ticket"],32),label=AgentProtocol.Text(row["label"],120);
                    AgentProtocol.Check(LiveCommon.IsId(key) && keys.Add(key) &&
                        !String.IsNullOrWhiteSpace(label) && !label.Any(Char.IsControl));
                    int x=AgentProtocol.Number(row["x"],0,65535), y=AgentProtocol.Number(row["y"],0,65535);
                    int w=AgentProtocol.Number(row["w"],1,65536),h=AgentProtocol.Number(row["h"],1,65536);
                    AgentProtocol.Check(x+w<=bounds.Right-bounds.Left && y+h<=bounds.Bottom-bounds.Top);
                    var area=new Rect { Left=bounds.Left+x,Top=bounds.Top+y,
                        Right=bounds.Left+x+w,Bottom=bounds.Top+y+h };
                    string id=Guid.NewGuid().ToString("N");
                    controls.Add(id,new Element { Handle=window,PageKey=key,Action="invoke",PageBounds=area });
                    rows.Add(new Map {{"control_id",id},{"action","invoke"},{"role","tab"},{"name",label},
                        {"value",AgentProtocol.Flag(row["selected"]) ? Selected : Unselected}});
                }
                Rect after;
                Check();
                if (!FrameBounds(out after) || !SameRect(bounds,after)) throw new LiveFailure("stale");
                return true;
            }
            catch (Exception)
            {
                for (int i=count;i<rows.Count;++i) controls.Remove((string)rows[i]["control_id"]);
                rows.RemoveRange(count,rows.Count-count);
                return false;
            }
        }

        private void SwitchQtPage(Element element)
        {
            Action check=delegate {
                Confirm();
                Check();
                if (!application.QtWidgets || !ClientDrawing() || window!=element.Handle ||
                    !IsWindowEnabled(window)) throw new LiveFailure("stale");
            };
            check();
            var result=ManagedFrames.WidgetPage(desktop,window,application.PrimaryPid,element.PageKey,check);
            if (result=="stale") throw new LiveFailure("stale");
            if (result!="verified") throw new LiveFailure("result");
        }
    }
}
