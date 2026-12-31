using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Accessibility;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal sealed partial class NativeSurface
    {
        // A native tree on a private station can be missing from the desktop
        // automation tree. Read its own published MSAA names, pairing each
        // accessibility ID with a live HTREEITEM in both directions. Never
        // accept item handles, message numbers or target paths from the client.
        [DllImport("oleacc.dll")]
        private static extern int AccessibleObjectFromWindow(IntPtr hwnd,uint objectId,ref Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out IAccessible tree);

        private sealed class TreeEntry
        {
            internal IntPtr Item, Parent;
            internal int AccessibleId, Depth;
            internal string Label, Name, Expansion;
            internal bool IsSelected;
            internal System.Windows.Rect Area;
            internal bool SameRow(TreeEntry other)
            {
                return other!=null && Item==other.Item && Parent==other.Parent && AccessibleId==other.AccessibleId &&
                    Label==other.Label && Expansion==other.Expansion &&
                    IsSelected==other.IsSelected && Area.Equals(other.Area);
            }
        }

        private static IntPtr TreeQuery(IntPtr h,uint message,IntPtr wp,IntPtr lp)
        {
            IntPtr value;
            if (SendMessageTimeout(h,message,wp,lp,0x23,350,out value)==IntPtr.Zero) throw new LiveFailure("stale");
            return value;
        }

        private static IntPtr RelativeItem(IntPtr h,int relation,IntPtr item)
        {
            return TreeQuery(h,0x110a,new IntPtr(relation),item); // TVM_GETNEXTITEM
        }

        private static bool NativeTree(string type) { return TypeIs(type,"SysTreeView32"); }

        private bool TreeReady(IntPtr h)
        {
            return h!=window && UsableHost(h) && NativeTree(ClassOf(h)) &&
                (GetWindowLong(h,-16) & 0x400)==0 && // no TVS_SINGLEEXPAND side effects
                TreeQuery(h,0x110f,IntPtr.Zero,IntPtr.Zero)==IntPtr.Zero && // no label editing
                (TreeQuery(h,0x112d,IntPtr.Zero,IntPtr.Zero).ToInt64() & 2)==0; // no multiselect
        }

        private static TreeEntry TreeInfo(IntPtr h,IAccessible tree,IntPtr item,System.Windows.Rect content)
        {
            IntPtr key=TreeQuery(h,0x112b,item,IntPtr.Zero); // TVM_MAPHTREEITEMTOACCID
            int id=key.ToInt32();
            if (id<=0 || TreeQuery(h,0x112a,key,IntPtr.Zero)!=item || !Equals(tree.get_accRole(id),0x24))
                return null; // not an outline item
            int flags=(int)tree.get_accState(id);
            // Skip unavailable, hidden, offscreen, protected and ambiguous items.
            if ((flags & (1|0x8000|0x10000|0x20000000))!=0 || (flags & 0x600)==0x600 ||
                (flags & 0x200000)==0) return null; // must be selectable
            int bits=TreeQuery(h,0x1127,item,new IntPtr(0xa2)).ToInt32(); // TVM_GETITEMSTATE
            if ((bits & 0x80)!=0 || (bits & 2)!=(flags & 2) || ((bits & 0x20)!=0)!=((flags & 0x200)!=0)) return null;
            int x,y,w,height;
            tree.accLocation(out x,out y,out w,out height,id);
            if (w<=0 || height<=0) return null;
            var area=new System.Windows.Rect(x,y,w,height);
            if (!content.Contains(area)) return null;
            string label=tree.get_accName(id);
            if (String.IsNullOrWhiteSpace(label) || label.Length>105 || Array.Exists(label.ToCharArray(),Char.IsControl) ||
                (int)tree.get_accState(id)!=flags || TreeQuery(h,0x112a,key,IntPtr.Zero)!=item)
                return null;
            return new TreeEntry { Item=item, Parent=RelativeItem(h,3,item), AccessibleId=id, Label=label, Name=label,
                Area=area, IsSelected=(bits & 2)!=0, Expansion=(flags & 0x200)!=0 ? "collapse" :
                    (flags & 0x400)!=0 ? "expand" : null };
        }

        private TreeEntry ReadTree(IntPtr h,IAccessible tree,System.Windows.Rect content,List<Map> items,
            StringBuilder text,TreeEntry expected,Stopwatch clock,out bool complete)
        {
            complete=false;
            if (!TreeReady(h)) return null;
            var parents=new Dictionary<IntPtr,TreeEntry>();
            var rows=new List<TreeEntry>();
            var names=new HashSet<string>(StringComparer.Ordinal);
            var duplicate=new HashSet<string>(StringComparer.Ordinal);
            bool partial=false;
            int count=TreeQuery(h,0x1110,IntPtr.Zero,IntPtr.Zero).ToInt32(); // TVM_GETVISIBLECOUNT
            IntPtr item=RelativeItem(h,5,IntPtr.Zero); // first visible
            for (int i=0;item!=IntPtr.Zero && i<count;i++)
            {
                if (i>=64 || clock.ElapsedMilliseconds>3000 || parents.ContainsKey(item)) return null;
                // If a parent is protected, clipped or outside the verified
                // view, do not read its descendants or publish unqualified names.
                IntPtr parentId=RelativeItem(h,3,item);
                TreeEntry parent=null;
                if (parentId!=IntPtr.Zero && (!parents.TryGetValue(parentId,out parent) || parent.Expansion!="collapse"))
                {
                    partial=true;
                    item=RelativeItem(h,6,item);
                    continue;
                }
                var row=TreeInfo(h,tree,item,content);
                if (row==null) partial=true;
                else
                {
                    if (row.Parent!=parentId) return null;
                    if (parent!=null)
                    {
                        row.Name=parent.Name+" › "+row.Label;
                        row.Depth=parent.Depth+1;
                    }
                    if (row.Name.Length>110 || row.Depth>12) return null;
                    parents.Add(item,row);
                    rows.Add(row);
                    if (!names.Add(row.Name)) duplicate.Add(row.Name);
                }
                item=RelativeItem(h,6,item); // next visible
            }
            foreach(var row in rows)
            {
                // Neither a duplicated visible path nor the order in which
                // two equally named nodes appeared is a reliable selector.
                bool ambiguous=false;
                for (var part=row;part!=null;part=part.Parent==IntPtr.Zero ? null : parents[part.Parent])
                    if (duplicate.Contains(part.Name)) { ambiguous=true; break; }
                if (ambiguous) continue;
                if (expected!=null)
                {
                    if (expected.SameRow(row) && expected.Name==row.Name && expected.Depth==row.Depth) return row;
                    continue;
                }
                if (items.Count>=LiveCommon.MaxControls || text.Length>460000) return null;
                text.AppendLine(row.Name).AppendLine(row.IsSelected ? Selected : Unselected);
                var select=new Accessible {Host=h,Tree=row,Pattern="select",Role="option",Label=row.Name,
                    Value=row.IsSelected ? Selected : Unselected};
                AddAccessible(items,select);
                if (row.Expansion==null) continue;
                if (items.Count>=LiveCommon.MaxControls) return null;
                var fold=Folding(h,row.Name,row.Expansion);
                fold.Tree=row;
                text.AppendLine(fold.Value);
                AddAccessible(items,fold);
            }
            complete=!partial && duplicate.Count==0;
            return null;
        }

        private bool ScanTree(IntPtr h,List<Map> items,StringBuilder text,Accessible expected,
            System.Windows.Rect content,Stopwatch clock)
        {
            if (!TreeReady(h)) throw new LiveFailure("stale");
            var iid=typeof(IAccessible).GUID;
            IAccessible tree;
            if (AccessibleObjectFromWindow(h,0xfffffffc,ref iid,out tree)<0 || tree==null) throw new LiveFailure("stale");
            try
            {
                bool done;
                var row=ReadTree(h,tree,content,items,text,expected==null ? null : expected.Tree,clock,out done);
                if (expected==null) return done;
                if (row==null || !TreeReady(h)) throw new LiveFailure("stale");
                Confirm();
                Check();
                // Re-read the actual row after the approval round trip. Never
                // toggle blindly or accept an item replaced under the same name.
                row=ReadTree(h,tree,content,null,null,expected.Tree,clock,out done);
                if (row==null || !TreeReady(h) || !content.Equals(AutomationClient(h)) ||
                    TreeQuery(h,0x112a,new IntPtr(row.AccessibleId),IntPtr.Zero)!=row.Item ||
                    !row.SameRow(TreeInfo(h,tree,row.Item,content)) || !TreeReady(h)) throw new LiveFailure("stale");
                bool select=expected.Pattern=="select";
                if (select && row.IsSelected) return true;
                if (!select && row.Expansion!=expected.Pattern) throw new LiveFailure("stale");
                Confirm();
                if (!application.QtWidgets && !SameWindowTitle(expected.DocumentTitle) || !TreeReady(h))
                    throw new LiveFailure("stale");
                try
                {
                    // TVM_SELECTITEM / TVM_EXPAND, no TVE_TOGGLE, no menu or keys.
                    IntPtr result=TreeQuery(h,select ? 0x110bu : 0x1102u,
                        new IntPtr(select ? 9 : expected.Pattern=="expand" ? 2 : 1),row.Item);
                    if (result==IntPtr.Zero || !TreeReady(h) || !content.Equals(AutomationClient(h)) ||
                        TreeQuery(h,0x112a,new IntPtr(row.AccessibleId),IntPtr.Zero)!=row.Item) throw new LiveFailure("result");
                    var after=TreeInfo(h,tree,row.Item,content);
                    if (after==null || after.AccessibleId!=row.AccessibleId || after.Label!=row.Label || after.Parent!=row.Parent ||
                        (select ? !after.IsSelected : after.Expansion!=(expected.Pattern=="expand" ? "collapse" : "expand")))
                        throw new LiveFailure("result");
                    return true;
                }
                catch(Exception) { throw new LiveFailure("result"); }
            }
            finally
            {
                try { if (Marshal.IsComObject(tree)) Marshal.ReleaseComObject(tree); }
                catch (InvalidComObjectException) { }
            }
        }
    }
}
