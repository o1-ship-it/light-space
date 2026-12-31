using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Windows.Automation;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal sealed partial class NativeSurface
    {
        // Do not retain a live automation proxy across requests. Resolve a
        // short-lived ID again below this one window, never from RootElement.
        private sealed class Accessible
        {
            internal IntPtr Host;
            internal TreeEntry Tree;
            internal int[] Runtime, ButtonId;
            internal long ListedAt;
            internal bool PressOffered;
            internal string ButtonSelection, DocumentTitle;
            internal string Label, Value, Pattern, Role;
            internal System.Windows.Rect Bounds;
            internal bool SameTarget(Accessible other)
            {
                return other!=null && Tree==null && other.Tree==null && Host==other.Host &&
                    Pattern==other.Pattern && Role==other.Role && Label==other.Label &&
                    Bounds.Equals(other.Bounds) && Runtime.SequenceEqual(other.Runtime);
            }
            internal bool Same(Accessible other)
            {
                return SameTarget(other) && Value==other.Value;
            }
        }

        private static bool Readable(AutomationElement node)
        {
            return Equals(node.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty,true),false);
        }

        private static Accessible Describe(AutomationElement node, uint pid, System.Windows.Rect content,
            StringBuilder text, out object pattern)
        {
            pattern=null;
            if (node.Current.ProcessId!=pid || !Readable(node) || node.Current.IsOffscreen) return null;
            var kind=node.Current.ControlType;
            var box=node.Current.BoundingRectangle;
            if (box.IsEmpty || !(box.Width>0 && box.Height>0) || !content.Contains(box)) return null;
            bool edit=kind==ControlType.Edit, button=kind==ControlType.Button || kind==ControlType.Hyperlink;
            bool toggle=kind==ControlType.CheckBox, select=kind==ControlType.RadioButton || kind==ControlType.ListItem ||
                kind==ControlType.TabItem || kind==ControlType.TreeItem;
            if (!edit && !button && !toggle && !select && kind!=ControlType.Text) return null;
            string label=LiveCommon.Clip(node.Current.Name,512), value="", role="", action="";
            bool enabled=node.Current.IsEnabled;
            if (edit)
            {
                if (!node.TryGetCurrentPattern(ValuePattern.Pattern,out pattern) || !Readable(node)) return null;
                var field=(ValuePattern)pattern;
                value=LiveCommon.Clip(field.Current.Value,32001);
                if (!Readable(node) || value.Length>32000) return null;
                if (!field.Current.IsReadOnly) {action="value"; role="text";}
            }
            else if (button && node.TryGetCurrentPattern(InvokePattern.Pattern,out pattern))
            {
                action="invoke";
                role=kind==ControlType.Hyperlink ? "link" : "button";
            }
            else if (toggle && node.TryGetCurrentPattern(TogglePattern.Pattern,out pattern))
            {
                action="toggle"; role="checkbox";
                var state=((TogglePattern)pattern).Current.ToggleState;
                value=state==ToggleState.On ? "已选中" : state==ToggleState.Off ? "未选中" : "部分选中";
            }
            else if (select && node.TryGetCurrentPattern(SelectionItemPattern.Pattern,out pattern))
            {
                action="select"; role="option";
                value=((SelectionItemPattern)pattern).Current.IsSelected ? "已选中" : "未选中";
            }
            else if (kind==ControlType.TabItem && node.TryGetCurrentPattern(InvokePattern.Pattern,out pattern))
            {
                // Some providers publish only the tab's default action. Do
                // not invent a selected state when none is available.
                action="invoke"; role="button";
            }
            if (text!=null)
            {
                if (!String.IsNullOrWhiteSpace(label)) text.AppendLine(label);
                if (!String.IsNullOrWhiteSpace(value)) text.AppendLine(value);
            }
            if (!enabled || action.Length==0 || !edit && String.IsNullOrWhiteSpace(label) || !Readable(node)) return null;
            var runtime=node.GetRuntimeId();
            if (runtime==null || runtime.Length==0 || runtime.Length>64) return null;
            return new Accessible {Runtime=runtime,Pattern=action,Role=role,Label=label,Value=value,Bounds=box};
        }

        private static Accessible Folding(IntPtr host,string name,string operation)
        {
            bool expanding=operation=="expand";
            return new Accessible { Host=host, Pattern=operation, Role=operation, Label=name,
                Value=expanding ? "已折叠" : "已展开" };
        }

        // Preserve the independent Select operation of a TreeItem. Expand
        // and Collapse get their own single-use IDs with an explicit direction.
        private static Accessible DescribeFold(IntPtr host,AutomationElement node,uint pid,
            System.Windows.Rect content,out object pattern,out bool closed)
        {
            closed=false;
            pattern=null;
            var kind=node.Current.ControlType;
            if (kind!=ControlType.TreeItem && kind!=ControlType.Group || node.Current.ProcessId!=pid ||
                !Readable(node) || !node.TryGetCurrentPattern(ExpandCollapsePattern.Pattern,out pattern)) return null;
            var current=((ExpandCollapsePattern)pattern).Current.ExpandCollapseState;
            closed=current==ExpandCollapseState.Collapsed;
            var area=node.Current.BoundingRectangle;
            if (!closed && current!=ExpandCollapseState.Expanded || node.Current.IsOffscreen || !node.Current.IsEnabled ||
                area.IsEmpty || area.Width<=0 || area.Height<=0 || !content.Contains(area)) return null;
            string name=node.Current.Name;
            var id=node.GetRuntimeId();
            if (String.IsNullOrWhiteSpace(name) || name.Length>110 || name.Any(Char.IsControl) ||
                id==null || id.Length==0 || id.Length>64 || !Readable(node)) return null;
            var operation=Folding(host,name,closed ? "expand" : "collapse");
            operation.Runtime=id;
            operation.Bounds=area;
            return operation;
        }

        private static void Fold(Accessible target,ExpandCollapsePattern pattern)
        {
            bool expand=target.Pattern=="expand";
            if (pattern.Current.ExpandCollapseState!=(expand ? ExpandCollapseState.Collapsed : ExpandCollapseState.Expanded))
                throw new LiveFailure("stale");
            if (expand) pattern.Expand(); else pattern.Collapse();
            if (pattern.Current.ExpandCollapseState!=(expand ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed))
                throw new LiveFailure("result");
        }

        private void AddAccessible(List<Map> items,Accessible item)
        {
            if (item.Tree!=null) item.Bounds=item.Tree.Area;
            item.ListedAt=Stopwatch.GetTimestamp();
            var id=Guid.NewGuid().ToString("N");
            string action=item.Pattern=="value" ? "set_text" : "invoke";
            string prefix=item.Pattern=="expand" ? "展开 · " : item.Pattern=="collapse" ? "折叠 · " : "";
            controls.Add(id,new Element {Access=item,Action=action});
            items.Add(new Map {{"control_id",id},{"action",action},{"role",item.Role},
                {"name",LiveCommon.Clip(prefix+(String.IsNullOrWhiteSpace(item.Label) ? "文本框" : item.Label),120)},
                {"value",LiveCommon.Clip(item.Value,200)}});
        }

        private static bool EmbeddedProvider(string type)
        {
            return NativeTree(type) || type.StartsWith("HwndWrapper[",StringComparison.Ordinal);
        }

        // A top-level UIA tree may contain all the same HWND-backed elements.
        // Keep the native checks authoritative, including masked edits.
        private bool ProviderBranch(AutomationElement node,uint pid,IntPtr host)
        {
            if (node.Current.ProcessId!=pid || node.Current.IsPassword || node.Current.ControlType==ControlType.TitleBar ||
                node.Current.ControlType==ControlType.Window || node.Current.ControlType==ControlType.MenuBar ||
                node.Current.ControlType==ControlType.Menu || node.Current.ControlType==ControlType.MenuItem) return false;
            var h=new IntPtr(node.Current.NativeWindowHandle);
            if (h==IntPtr.Zero || h==host) return true;
            if (!Own(h) || !IsChild(host,h) || !EnabledControl(h)) return false;
            var type=ClassOf(h);
            return !Edit(type) && !TypeIs(type,"Static") && !TypeIs(type,"Button") &&
                !TypeIs(type,"ListBox") && !TypeIs(type,"ComboBox") && !EmbeddedProvider(type);
        }

        private bool UsableHost(IntPtr host)
        {
            return Tagged(host) && (host==window || EnabledControl(host) && EmbeddedProvider(ClassOf(host))) &&
                IsWindowEnabled(host) && VisibleInTask(host);
        }

        private static bool RepeatedLabel(AutomationElement node, TreeWalker walker)
        {
            bool button=node.Current.ControlType==ControlType.Button;
            if (!button && node.Current.ControlType!=ControlType.Text) return false;
            var parent=walker.GetParent(node);
            if (parent==null || parent.Current.ProcessId!=node.Current.ProcessId || parent.Current.IsPassword) return false;
            var kind=parent.Current.ControlType;
            object ignored;
            bool expander=kind==ControlType.Group && parent.TryGetCurrentPattern(ExpandCollapsePattern.Pattern,out ignored) &&
                (!button || node.TryGetCurrentPattern(TogglePattern.Pattern,out ignored));
            return (expander || !button && (kind==ControlType.TreeItem || kind==ControlType.TabItem || kind==ControlType.ListItem)) &&
                Readable(parent) && Readable(node) && parent.Current.Name==node.Current.Name;
        }

        private System.Windows.Rect AutomationClient(IntPtr host)
        {
            if (!UsableHost(host)) throw new LiveFailure("stale");
            Rect client;
            var origin=new System.Drawing.Point();
            if (!GetClientRect(window,out client) || !ClientToScreen(window,ref origin)) throw new LiveFailure("window");
            var content=new System.Windows.Rect(origin.X,origin.Y,client.Right,client.Bottom);
            if (host!=window)
            {
                var p=new System.Drawing.Point();
                if (!GetClientRect(host,out client) || !ClientToScreen(host,ref p)) throw new LiveFailure("stale");
                content.Intersect(new System.Windows.Rect(p.X,p.Y,client.Right,client.Bottom));
            }
            return content;
        }

        // Some Qt accessibility providers expose whole layout panels as
        // anonymous Buttons (including the parent of a device table).
        // Descend only within the selected independent Qt window. This never
        // makes the panel actionable or exempts it from pointer hit checks.
        private bool QtPanel(IntPtr host, AutomationElement node, System.Windows.Rect content)
        {
            if (application.Local || host!=window || !ClassOf(host).StartsWith("Qt",StringComparison.Ordinal) ||
                !Readable(node) || node.Current.IsOffscreen || !node.Current.IsEnabled ||
                !String.IsNullOrEmpty(node.Current.Name)) return false;
            var handle=new IntPtr(node.Current.NativeWindowHandle);
            var box=node.Current.BoundingRectangle;
            return (handle==IntPtr.Zero || handle==host) && !box.IsEmpty &&
                box.Width>0 && box.Height>0 && content.Contains(box);
        }

        // Qt publishes an editable combo's underlying text via the parent
        // ValuePattern, even when the edit is masked. Only describe a plain
        // list-only combo. Never offer a selection action on its hidden list.
        private static void DescribeQtChoice(AutomationElement node,System.Windows.Rect content,uint pid,
            StringBuilder text)
        {
            if (text==null || !Readable(node) || node.Current.IsOffscreen || !node.Current.IsEnabled) return;
            var box=node.Current.BoundingRectangle;
            if (box.IsEmpty || box.Width<=0 || box.Height<=0 || !content.Contains(box)) return;
            var raw=TreeWalker.RawViewWalker;
            var list=raw.GetFirstChild(node);
            if (list==null || list.Current.ProcessId!=pid || list.Current.ControlType!=ControlType.List ||
                raw.GetNextSibling(list)!=null) return;
            object pattern;
            if (!node.TryGetCurrentPattern(ValuePattern.Pattern,out pattern)) return;
            string label=node.Current.Name;
            string value=((ValuePattern)pattern).Current.Value;
            if (!Readable(node) || node.Current.ProcessId!=pid || node.Current.IsOffscreen ||
                !box.Equals(node.Current.BoundingRectangle) || raw.GetNextSibling(list)!=null ||
                !Automation.Compare(list,raw.GetFirstChild(node)) ||
                String.IsNullOrWhiteSpace(value) || value.Length>256 || value.Any(Char.IsControl)) return;
            if (!String.IsNullOrWhiteSpace(label) && label.Length<=120 && !label.Any(Char.IsControl))
                text.AppendLine(label);
            text.AppendLine(value);
        }

        // Do not reuse an old pattern across the final authorization callback.
        // Re-read the provider's identity and sensitivity before reading values,
        // then compare the complete actionable description and its fresh pattern.
        private object CurrentAccessible(Accessible expected, AutomationElement node, uint pid,
            System.Windows.Rect content, string written = null)
        {
            Check();
            IntPtr host=expected.Host;
            if (!UsableHost(host) || !content.Equals(AutomationClient(host)) || !ProviderBranch(node,pid,host) ||
                !Readable(node) || !node.Current.IsEnabled || node.Current.IsOffscreen ||
                !expected.Bounds.Equals(node.Current.BoundingRectangle) ||
                !expected.Runtime.SequenceEqual(node.GetRuntimeId())) throw new LiveFailure("stale");
            bool fold=expected.Pattern=="expand" || expected.Pattern=="collapse", closed;
            object pattern;
            var fresh=fold ? DescribeFold(host,node,pid,content,out pattern,out closed) :
                Describe(node,pid,content,null,out pattern);
            if (fresh==null || !IsWindowEnabled(window) || !UsableHost(host)) throw new LiveFailure("stale");
            fresh.Host=host;
            if (!application.QtWidgets && !SameWindowTitle(expected.DocumentTitle) ||
                !expected.SameTarget(fresh) || !Readable(node) || !node.Current.IsEnabled ||
                (written==null ? expected.Value!=fresh.Value :
                    fresh.Pattern!="value" || fresh.Value.Replace("\r\n","\n")!=written.Replace("\r\n","\n")))
                throw new LiveFailure("stale");
            return pattern;
        }

        // Inspect only this client rectangle and its own descendants. Exclude
        // title-bar commands, invisible entries, foreign PIDs and password subtrees.
        private bool ScanAccessible(IntPtr host,List<Map> items, StringBuilder text, Accessible expected, string value, Stopwatch clock,bool press=false)
        {
            Check();
            uint pid;
            if (DesktopNative.GetWindowThreadProcessId(window,out pid)==0) throw new LiveFailure("window");
            var content=AutomationClient(host);
            if (NativeTree(ClassOf(host)))
            {
                if (expected!=null && expected.Tree==null) throw new LiveFailure("stale");
                return ScanTree(host,items,text,expected,content,clock);
            }
            var root=AutomationElement.FromHandle(host);
            if (root==null || root.Current.ProcessId!=pid || root.Current.NativeWindowHandle!=host.ToInt32() ||
                root.Current.IsPassword || root.Current.ControlType==ControlType.Edit)
                throw new LiveFailure("stale");
            bool foldTarget=expected!=null && (expected.Pattern=="expand" || expected.Pattern=="collapse");
            var walker=TreeWalker.ControlViewWalker;
            var stack=new Stack<AutomationElement>();
            int count=0;
            var node=walker.GetFirstChild(root);
            while (node!=null)
            {
                if (++count>250 || clock.ElapsedMilliseconds>3000 ||
                    items!=null && (items.Count>=LiveCommon.MaxControls || text.Length>460000))
                {
                    if (expected!=null) throw new LiveFailure("stale");
                    return false;
                }
                bool branch=ProviderBranch(node,pid,host), closed=false;
                if (branch && !RepeatedLabel(node,walker))
                {
                    object pattern;
                    var fold=DescribeFold(host,node,pid,content,out pattern,out closed);
                    var item=foldTarget ? fold : Describe(node,pid,content,text,out pattern);
                    // In an opted-in Qt task, use the verified page operation.
                    // InvokePattern on a Qt tab can succeed without switching.
                    if (application.QtWidgets && host==window && node.Current.ControlType==ControlType.TabItem)
                        item=null;
                    if (node.Current.ControlType==ControlType.ComboBox && !application.Local &&
                        ClassOf(host).StartsWith("Qt",StringComparison.Ordinal))
                    {
                        // Never expose a hidden list or editable combo subtree,
                        // even when its structure or visibility is uncertain.
                        closed=true;
                        if (host==window && expected==null) DescribeQtChoice(node,content,pid,text);
                    }
                    if (expected==null && fold!=null && !readOnly && IsWindowEnabled(window))
                    {
                        if (node.Current.ControlType==ControlType.Group) text.AppendLine(fold.Label);
                        text.AppendLine(fold.Value);
                        if (items.Count<LiveCommon.MaxControls-(item==null ? 0 : 1)) AddAccessible(items,fold);
                        else if (item==null) return false;
                    }
                    if (item!=null && IsWindowEnabled(window))
                    {
                        item.Host=host;
                        if (expected!=null && expected.Same(item))
                        {
                            Check();
                            if (!Readable(node) || !node.Current.IsEnabled || node.Current.ProcessId!=pid ||
                                !IsWindowEnabled(window) || node.Current.IsOffscreen) throw new LiveFailure("stale");
                            Confirm();
                            pattern=CurrentAccessible(expected,node,pid,content);
                            Confirm();
                            if (!UsableHost(host)) throw new LiveFailure("stale");
                            if (!press) pattern=CurrentAccessible(expected,node,pid,content);
                            try
                            {
                                if (press) PressQtTool(host,node,expected);
                                else if (foldTarget) Fold(item,(ExpandCollapsePattern)pattern);
                                else if (item.Pattern=="value")
                                {
                                    var field=(ValuePattern)pattern;
                                    field.SetValue(value);
                                    try { CurrentAccessible(expected,node,pid,content,value); }
                                    catch (LiveFailure) { throw new LiveFailure("result"); }
                                }
                                else if (item.Pattern=="invoke")
                                {
                                    if (application!=null && application.Local && ClassOf(window).StartsWith("Qt",StringComparison.Ordinal))
                                        InvokeQt(host,()=> (InvokePattern)CurrentAccessible(expected,node,pid,content));
                                    else ((InvokePattern)pattern).Invoke();
                                }
                                else if (item.Pattern=="toggle")
                                {
                                    var toggle=(TogglePattern)pattern;
                                    var before=toggle.Current.ToggleState;
                                    toggle.Toggle();
                                    if (toggle.Current.ToggleState==before) throw new LiveFailure("result");
                                }
                                else if (item.Pattern=="select")
                                {
                                    var choice=(SelectionItemPattern)pattern;
                                    if (!choice.Current.IsSelected) choice.Select();
                                    if (!choice.Current.IsSelected) throw new LiveFailure("result");
                                }
                                else throw new LiveFailure("unsupported");
                                return true;
                            }
                            catch (LiveFailure failure)
                            {
                                if (press && failure.Code=="point") throw new LiveFailure("press_target");
                                throw;
                            }
                            catch (Exception) { throw new LiveFailure("result"); }
                        }
                        if (expected==null && !readOnly)
                        {
                            AddAccessible(items,item);
                        }
                    }
                }
                var sibling=walker.GetNextSibling(node);
                // Descending into an edit risks exposing protected internal content.
                if (branch && !closed && node.Current.ControlType!=ControlType.Edit &&
                    (node.Current.ControlType!=ControlType.Button || QtPanel(host,node,content)) &&
                    node.Current.ControlType!=ControlType.CheckBox && node.Current.ControlType!=ControlType.RadioButton &&
                    node.Current.ControlType!=ControlType.Text && stack.Count<24)
                {
                    var child=walker.GetFirstChild(node);
                    if (child!=null)
                    {
                        if (sibling!=null) stack.Push(sibling);
                        node=child;
                        continue;
                    }
                }
                node=sibling ?? (stack.Count==0 ? null : stack.Pop());
            }
            if (expected!=null) throw new LiveFailure("stale");
            return true;
        }

        // A framework may draw several logical controls in one HWND (WPF,
        // Qt, etc.). Compare the dispatched coordinates with its own automation
        // descendants, without reading values or performing global hit testing.
        private void CheckLogicalTarget(IntPtr control, System.Drawing.Point[] route,Accessible expected=null,AutomationElement target=null)
        {
            if (control!=window && !ClassOf(control).StartsWith("HwndWrapper",StringComparison.Ordinal) &&
                !ClassOf(control).StartsWith("Qt",StringComparison.Ordinal)) return;
            if (pendingInvoke!=null && pendingInvoke.IsAlive) throw new LiveFailure("point");
            try
            {
                uint pid;
                var root=AutomationElement.FromHandle(control);
                if (DesktopNative.GetWindowThreadProcessId(control,out pid)==0 || root==null ||
                    root.Current.ProcessId!=pid || root.Current.NativeWindowHandle!=control.ToInt32() ||
                    root.Current.IsPassword || root.Current.ControlType==ControlType.Edit) throw new LiveFailure("point");
                // Fetch the non-content properties of one element in a single
                // provider round trip. Keep the bounded walk and never cache
                // descendants, names or values across dispatches.
                var request=new CacheRequest {TreeScope=TreeScope.Element};
                request.Add(AutomationElement.BoundingRectangleProperty);
                request.Add(AutomationElement.IsPasswordProperty);
                request.Add(AutomationElement.ControlTypeProperty);
                request.Add(AutomationElement.ProcessIdProperty);
                request.Add(AutomationElement.IsOffscreenProperty);
                request.Add(AutomationElement.IsEnabledProperty);
                var walker=TreeWalker.ControlViewWalker;
                var stack=new Stack<AutomationElement>();
                var clock=Stopwatch.StartNew();
                var node=walker.GetFirstChild(root,request);
                int count=0;
                var proof=expected==null ? null : new PressProof();
                while (node!=null)
                {
                    if (++count>250 || clock.ElapsedMilliseconds>2300) throw new LiveFailure("point");
                    var box=node.Cached.BoundingRectangle;
                    bool field=node.Cached.IsPassword || node.Cached.ControlType==ControlType.Edit;
                    if (box.IsEmpty && field && !node.Cached.IsOffscreen) throw new LiveFailure("point");
                    int hits=route.Count(p=>box.Contains(p.X,p.Y));
                    if (proof!=null)
                    {
                        bool sameLabel=!field && node.Cached.ProcessId==pid && !node.Cached.IsOffscreen &&
                            node.Cached.ControlType==ControlType.CheckBox && Readable(node) &&
                            String.Equals(node.Current.Name.Trim(),expected.Label.Trim(),StringComparison.OrdinalIgnoreCase);
                        bool same=sameLabel && expected.Runtime.SequenceEqual(node.GetRuntimeId()) &&
                            box.Equals(expected.Bounds) && Automation.Compare(node,target);
                        proof.Observe(sameLabel,same,hits!=0,hits!=0 && !same && IsContainerOf(node,target,root,walker));
                    }
                    if (hits!=0 && (hits!=route.Length || field || node.Cached.ProcessId!=pid ||
                        !node.Cached.IsEnabled || node.Cached.IsOffscreen)) throw new LiveFailure("point");
                    var sibling=walker.GetNextSibling(node,request);
                    if (!field && node.Cached.ProcessId==pid && node.Cached.ControlType!=ControlType.TitleBar)
                    {
                        var child=walker.GetFirstChild(node,request);
                        if (child!=null)
                        {
                            if (sibling!=null) stack.Push(sibling);
                            node=child;
                            continue;
                        }
                    }
                    node=sibling ?? (stack.Count==0 ? null : stack.Pop());
                }
                if (proof!=null && !proof.Unique) throw new LiveFailure("point");
            }
            catch (Exception) { throw new LiveFailure("point"); }
        }

        private System.Threading.Thread pendingInvoke;

        // Some Qt providers keep Invoke on the stack until their modal menu closes.
        // Only the local per-job helper uses this path. Never reissue an ambiguous action.
        private void InvokeQt(IntPtr host, Func<InvokePattern> current)
        {
            if (pendingInvoke!=null && pendingInvoke.IsAlive) throw new LiveFailure("result");
            var before=TopWindows();
            Exception error=null;
            int dispatched=0;
            var worker=new System.Threading.Thread(delegate()
            {
                try
                {
                    application.VerifyDesktop();
                    if (!UsableHost(host)) throw new LiveFailure("stale");
                    Confirm();
                    var pattern=current();
                    // No IPC, target lookup or mutable workspace access after dispatch.
                    System.Threading.Volatile.Write(ref dispatched,1);
                    pattern.Invoke();
                }
                catch(Exception ex) { error=ex; }
            });
            worker.IsBackground=true;
            worker.SetApartmentState(System.Threading.ApartmentState.MTA);
            pendingInvoke=worker;
            worker.Start();
            while (!worker.Join(160))
            {
                if (System.Threading.Volatile.Read(ref dispatched)==0) continue;
                if (TopWindows().Any(h=>!before.Contains(h)))
                {
                    if (worker.Join(180)) break;
                    // We observed a new task window, not completion. Preserve the
                    // session for inspection instead of blocking until job timeout.
                    throw new LiveFailure("result");
                }
            }
            if (error!=null) throw error;
        }

        private void ActAccessible(Accessible target,string value,bool press)
        {
            if (pendingInvoke!=null && pendingInvoke.IsAlive) throw new LiveFailure("result");
            try { ScanAccessible(target.Host,null,null,target,value,Stopwatch.StartNew(),press); }
            catch (LiveFailure) { throw; }
            catch (Exception) { throw new LiveFailure("stale"); }
        }
    }
}
