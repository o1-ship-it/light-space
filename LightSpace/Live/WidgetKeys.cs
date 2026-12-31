using System;
using System.Collections.Generic;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal sealed partial class NativeSurface
    {
        private static readonly string[] WidgetEditing = {
            "home","end","ctrl+a","ctrl+home","ctrl+end","shift+home","shift+end","insert_text"
        };

        // The app keeps the original text and selection. We receive only the
        // ordinary key-target preview and a private, single-use capability.
        private Map[] WidgetKeyTargets(Rect origin)
        {
            if (!ClientDrawing() || !IsWindowEnabled(window)) throw new LiveFailure("key_target");
            var reply=ManagedFrames.WidgetKey(desktop,window,application.PrimaryPid);
            if (reply=="stale") throw new LiveFailure("key_target");
            var decoded=Wire.Decode(reply);
            AgentProtocol.Keys(decoded,"items");
            var keys=new HashSet<string>();
            var result=new List<Map>();
            foreach (var entry in AgentProtocol.Items(decoded["items"],48))
            {
                var row=entry as Map;
                AgentProtocol.Keys(row,"ticket","name","preview","selection_start","selection_end","length",
                    "x","y","width","height");
                string token=AgentProtocol.Text(row["ticket"],32);
                string name=AgentProtocol.Text(row["name"],120);
                string preview=AgentProtocol.Text(row["preview"],200);
                int length=AgentProtocol.Number(row["length"],0,32000);
                int start=AgentProtocol.Number(row["selection_start"],0,length);
                AgentProtocol.Number(row["selection_end"],start,length);
                int x=AgentProtocol.Number(row["x"],0,4095),y=AgentProtocol.Number(row["y"],0,4095);
                int width=AgentProtocol.Number(row["width"],1,4096),height=AgentProtocol.Number(row["height"],1,4096);
                AgentProtocol.Check(LiveCommon.IsId(token) && keys.Add(token) &&
                    x+width<=origin.Right-origin.Left && y+height<=origin.Bottom-origin.Top &&
                    preview.Length<=length && (length<=200 ? length==preview.Length : preview.Length>=199));
                if (!Operation.ProgramText(name,120) || !Operation.ProgramText(preview,200)) continue;
                string id=Guid.NewGuid().ToString("N");
                keyTargets.Add(id,new KeyTarget {Window=window, WidgetKey=token, Role="text",
                    Keys=WidgetEditing, Bounds=origin});
                row.Remove("ticket");
                row["target_id"]=id;
                row["name"]=String.IsNullOrWhiteSpace(name) ? "文本框" : name;
                row["role"]="text";
                row["keys"]=WidgetEditing;
                result.Add(row);
            }
            Rect after;
            Check();
            if (!FrameBounds(out after) || !SameRect(origin,after)) throw new LiveFailure("key_target");
            return result.ToArray();
        }

        private bool ApplyWidgetKey(KeyTarget target,string key,string value)
        {
            if (value.IndexOfAny(new[]{'\r','\n','\t'})>=0) throw new LiveFailure("key");
            Action authorize=delegate {
                Confirm();
                Check();
                Rect bounds;
                if (readOnly || target.Window!=window || target.Age.ElapsedMilliseconds>60000 ||
                    !application.QtWidgets || !ClientDrawing() || !IsWindowEnabled(window) ||
                    !FrameBounds(out bounds) || !SameRect(target.Bounds,bounds))
                    throw new LiveFailure("key_target");
            };
            authorize();
            string result=ManagedFrames.WidgetKey(desktop,window,application.PrimaryPid,target.WidgetKey,key,value,authorize);
            if (result=="stale") throw new LiveFailure("key_target");
            if (result!="verified") throw new LiveFailure("result");
            return true;
        }
    }
}
