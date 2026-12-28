using System;
using System.Collections.Generic;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal sealed partial class NativeSurface
    {
        // Unicode AkelEdit responds to WM_GETTEXT/WM_SETTEXT but may change
        // EM_GETOPTIONS.ECO_READONLY without changing its window style.
        // Never offer whole-buffer edits for partial text or ambiguous titles.
        private bool WritableDocument(IntPtr h,string title,string value)
        {
            int options,length;
            return !readOnly && title.Length>0 && title.Length<160 && value.Length<32000 &&
                IntegerMessage(h,0x44e,0,out options) && (options&0x800)==0 &&
                IntegerMessage(h,14,0,out length) && length==value.Length &&
                TextOf(window,160)==title;
        }

        // Some native dialogs create their labels *after* both edit boxes.
        // Only associate a unique left-hand label on the same row. Ignore
        // unrelated subtrees and only consider text already read by Inspect.
        private sealed class DialogLabel
        {
            internal IntPtr Handle;
            internal string Text;
            internal Rect Bounds;
        }

        private void LabelFields(List<Map> items,List<DialogLabel> labels)
        {
            if (labels.Count==0) return;
            foreach (var item in items)
            {
                if (!Equals(item["name"],"文本框") || !Equals(item["action"],"set_text")) continue;
                var field=controls[(string)item["control_id"]];
                if (field.Access!=null || !Tagged(field.Handle)) continue;
                var parent=GetAncestor(field.Handle,1);
                if (parent!=window && !(TypeIs(ClassOf(parent),"ComboBox") && GetAncestor(parent,1)==window)) continue;
                Rect r;
                if (!GetWindowRect(field.Handle,out r) || r.Bottom<=r.Top) continue;
                DialogLabel candidate=null;
                foreach (var label in labels)
                {
                    var box=label.Bounds;
                    long gap=(long)r.Left-box.Right;
                    long mid=((long)box.Top+box.Bottom)/2;
                    if (gap<0 || gap>160 || mid<r.Top || mid>=r.Bottom) continue;
                    if (candidate!=null) { candidate=null; break; }
                    candidate=label;
                }
                if (candidate==null || !Tag(candidate.Handle)) continue;
                item["name"]=candidate.Text.Replace("&","").Trim();
                field.Label=candidate;
            }
        }

        private bool SameField(Element field)
        {
            if (field.Class=="AkelEditW" && !WritableDocument(field.Handle,field.DocumentTitle,field.Caption)) return false;
            var label=field.Label;
            Rect r;
            return label==null || Tagged(label.Handle) && Inspectable(label.Handle,false) &&
                GetAncestor(label.Handle,1)==window && GetWindowRect(label.Handle,out r) &&
                SameRect(label.Bounds,r) && TextOf(label.Handle,512)==label.Text;
        }
    }
}

