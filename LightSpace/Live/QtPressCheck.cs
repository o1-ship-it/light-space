using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using Accessibility;
using Role=System.Windows.Forms.AccessibleRole;
using State=System.Windows.Forms.AccessibleStates;

namespace LightSpace
{
    internal sealed partial class NativeSurface
    {
        // UIA through the MSAA bridge can supply a position-based runtime ID.
        // Keep the Qt object's own opaque ID as well. Neither ID leaves the
        // agent. No desktop-wide element lookup and no global input.
        private sealed class QtPressCheck
        {
            [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface Services
            {
                [PreserveSig] int QueryService(ref Guid service,ref Guid iid,
                    [MarshalAs(UnmanagedType.Interface)] out Extended result);
            }

            [ComImport, Guid("F8B80ADA-2C44-48D0-89BE-5FF23C9CD875"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface Extended
            {
                // IAccessibleEx, up to GetRuntimeId. Never request a different
                // object by an externally supplied child ID.
                void GetObjectForChild(int child,out IntPtr value);
                void GetIAccessiblePair(out IntPtr value,out int child);
                [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType=VarEnum.VT_I4)]
                int[] GetRuntimeId();
            }

            [DllImport("oleacc.dll")]
            private static extern int AccessibleChildren(IAccessible parent,int start,int count,
                [Out,MarshalAs(UnmanagedType.LPArray,SizeParamIndex=2)] object[] children,out int have);

            private readonly Accessible expected;
            private readonly Point point;
            private readonly List<int> structure=new List<int>();
            private int count,labels;
            private readonly Stopwatch timer=Stopwatch.StartNew();
            private const State Hidden=State.Invisible|State.Offscreen;
            private const State Blocked=Hidden|State.Protected|State.Unavailable;
            private QtPressCheck(Accessible item)
            {
                expected=item;
                var b=item.Bounds;
                point=new Point(checked((int)(b.X+b.Width/2)),checked((int)(b.Y+b.Height/2)));
            }

            private static void Release(object o)
            {
                if (o!=null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o);
            }

            private static int[] Identity(IAccessible button)
            {
                var services=button as Services;
                var iid=typeof(Extended).GUID;
                Extended provider=null;
                try
                {
                    if (services!=null && services.QueryService(ref iid,ref iid,out provider)==0 && provider!=null)
                    {
                        var id=provider.GetRuntimeId();
                        if (id!=null && id.Length>0 && id.Length<=64) return id;
                    }
                    throw new LiveFailure("point");
                }
                finally { Release(provider); }
            }

            private static IAccessible Client(IntPtr host)
            {
                var iid=typeof(IAccessible).GUID;
                IAccessible root;
                if (AccessibleObjectFromWindow(host,0xfffffffc,ref iid,out root)==0 && root!=null) return root;
                Release(root);
                throw new LiveFailure("point");
            }

            private int[] Target(IAccessible button,State state,int x,int y,int w,int h)
            {
                var box=expected.Bounds;
                if ((state&(Blocked|State.Pressed|State.Mixed))!=0 || x!=box.X || y!=box.Y ||
                    w!=box.Width || h!=box.Height || !box.Contains(point.X,point.Y) ||
                    button.get_accName(0)!=expected.Label) throw new LiveFailure("point");
                if (((state&State.Checked)!=0 ? "已选中" : "未选中")!=expected.Value) throw new LiveFailure("stale");
                return Identity(button);
            }

            private int[] Hit(IAccessible root)
            {
                var hit=root.accHitTest(point.X,point.Y);
                try
                {
                    var button=hit as IAccessible;
                    if (button==null || (Role)(int)button.get_accRole(0)!=Role.CheckButton)
                        throw new LiveFailure("point");
                    var state=(State)(int)button.get_accState(0);
                    int x,y,w,h;
                    button.accLocation(out x,out y,out w,out h,0);
                    return Target(button,state,x,y,w,h);
                }
                finally { Release(hit); }
            }

            internal static int[] AtInspection(Accessible item)
            {
                IAccessible root=null;
                try
                {
                    root=Client(item.Host);
                    return new QtPressCheck(item).Hit(root);
                }
                catch (Exception) { return null; }
                finally { Release(root); }
            }

            // Inspect only non-content properties and visible checkbox names.
            // Unknown child representations, partial enumerations and missing
            // geometry are unsafe. The sole exception is documented below.
            private bool Observe(IAccessible node,int depth,bool closedCombo)
            {
                var role=(Role)(int)node.get_accRole(0);
                var state=(State)(int)node.get_accState(0);
                // Editable Qt combinations can also contain an edit, including
                // a masked field. Inspect neither its name nor its value.
                if (closedCombo && role!=Role.List && role!=Role.Text) throw new LiveFailure("point");
                bool field=role==Role.Text || (state&State.Protected)!=0;
                structure.Add((int)role);
                structure.Add((int)state);
                int x,y,w,h;
                bool hit;
                try
                {
                    node.accLocation(out x,out y,out w,out h,0);
                    if (w<0 || h<0 || (w==0 || h==0) && field && (state&Hidden)==0)
                        throw new LiveFailure("point");
                    hit=point.X>=x && point.Y>=y && point.X<x+(long)w && point.Y<y+(long)h;
                    structure.Add(0);
                    structure.Add(x); structure.Add(y); structure.Add(w); structure.Add(h);
                }
                catch (COMException ex)
                {
                    // Qt exposes the backing list of a closed combo outside
                    // this route without an accLocation. Bind its exact ID,
                    // shape and descendants on both sides of confirmation.
                    if (ex.ErrorCode!=unchecked((int)0x80020003) || !closedCombo ||
                        role!=Role.List || (state&(State.Expanded|State.Protected))!=0) throw;
                    var id=Identity(node);
                    structure.Add(id.Length);
                    structure.AddRange(id);
                    hit=false;
                    x=y=w=h=0;
                }
                if (hit && (field || closedCombo || (state&Blocked)!=0)) throw new LiveFailure("point");

                bool target=false;
                if (role==Role.CheckButton && !field && (state&Hidden)==0 &&
                    String.Equals(node.get_accName(0).Trim(),expected.Label.Trim(),StringComparison.OrdinalIgnoreCase))
                {
                    if (++labels>1 || !hit || !Target(node,state,x,y,w,h).SequenceEqual(expected.ButtonId))
                        throw new LiveFailure("point");
                    target=true;
                }
                bool below=!field && role!=Role.TitleBar && Children(node,depth+1,
                    role==Role.ComboBox && !hit && (state&State.Expanded)==0);
                if (hit && !target && (!below ||
                    role!=Role.Pane && role!=Role.ToolBar && role!=Role.Grouping && role!=Role.Client &&
                    role!=Role.PageTab && role!=Role.PageTabList && role!=Role.PropertyPage))
                    throw new LiveFailure("point");
                return below || target;
            }

            private bool Children(IAccessible parent,int depth,bool closedCombo)
            {
                if (depth>24 || timer.ElapsedMilliseconds>250) throw new LiveFailure("point");
                int size=parent.accChildCount;
                if (size<0 || size>250-count) throw new LiveFailure("point");
                count+=size;
                structure.Add(size);
                if (size==0) return false;
                var children=new object[size];
                try
                {
                    int have;
                    if (AccessibleChildren(parent,0,size,children,out have)!=0 || have!=size)
                        throw new LiveFailure("point");
                    bool found=false;
                    foreach (object child in children)
                    {
                        var accessible=child as IAccessible;
                        if (accessible==null) throw new LiveFailure("point");
                        if (closedCombo && size>2) throw new LiveFailure("point");
                        found|=Observe(accessible,depth,closedCombo);
                    }
                    return found;
                }
                finally { foreach (object child in children) Release(child); }
            }

            internal static QtPressCheck Validate(Accessible item,QtPressCheck prior)
            {
                IAccessible root=null;
                try
                {
                    if (item.ButtonId==null) throw new LiveFailure("point");
                    var fresh=new QtPressCheck(item);
                    root=Client(item.Host);
                    if (!fresh.Children(root,0,false) || fresh.labels!=1 ||
                        prior!=null && !fresh.structure.SequenceEqual(prior.structure) ||
                        !fresh.Hit(root).SequenceEqual(item.ButtonId))
                        throw new LiveFailure("point");
                    return fresh;
                }
                catch (LiveFailure) { throw; }
                catch (Exception) { throw new LiveFailure("point"); }
                finally { Release(root); }
            }
        }
    }
}
