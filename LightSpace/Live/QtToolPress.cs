using System;
using System.Drawing;
using System.Diagnostics;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;
using System.Linq;
using System.Windows.Automation;

namespace LightSpace
{
    internal sealed partial class NativeSurface
    {
        // Offer candidates only for this inspection. Every operation
        // is checked again against the live tree and the current grant.
        private void MarkPressCandidates(List<Map> items,string selection)
        {
            if (application.Local || readOnly || !ClassOf(window).StartsWith("Qt",StringComparison.Ordinal)) return;
            var named=items.Where(row=>Equals(row["role"],"checkbox"))
                .GroupBy(row=>((string)row["name"]).Trim(),StringComparer.OrdinalIgnoreCase);
            foreach (var group in named)
            {
                if (group.Count()!=1 || group.Key.Length==0) continue;
                var row=group.First();
                Element element;
                if (!controls.TryGetValue((string)row["control_id"],out element)) continue;
                var info=element.Access;
                if (info!=null && info.Host==window && info.Pattern=="toggle" && !String.IsNullOrWhiteSpace(info.Label) &&
                    info.Label.Length<120 && info.Bounds.Width>=6 && info.Bounds.Width<=512 &&
                    info.Bounds.Height>=6 && info.Bounds.Height<=192)
                {
                    if (application.QtWidgets)
                    {
                        if (!LiveCommon.IsId(selection)) continue;
                        info.ButtonSelection=selection;
                    }
                    else if (UsableHost(info.Host) && Own(info.Host))
                        info.ButtonId=QtPressCheck.AtInspection(info);
                    row["press_candidate"]=true;
                    info.PressOffered=true;
                }
            }
        }

        // Some Qt toolbar providers expose Toggle as setChecked only. This
        // separately approved operation presses one named, freshly resolved
        // checkbox. No coordinates are accepted from the caller.
        private void PressQtTool(IntPtr host,AutomationElement node,Accessible item)
        {
            if (application.Local || readOnly || host!=window || item.Pattern!="toggle" ||
                item.Role!="checkbox" || !ClassOf(window).StartsWith("Qt",StringComparison.Ordinal) ||
                String.IsNullOrWhiteSpace(item.Label) || item.Label.Length>=120)
                throw new LiveFailure("unsupported");
            if (!item.PressOffered) throw new LiveFailure("point");
            SeparateQtStrokes();
            var bounds=item.Bounds;
            if (bounds.Width<6 || bounds.Height<6 || bounds.Width>512 || bounds.Height>192 ||
                !AutomationClient(host).Contains(bounds)) throw new LiveFailure("point");
            var point=new Point(checked((int)(bounds.X+bounds.Width/2)),checked((int)(bounds.Y+bounds.Height/2)));
            Rect box;
            Point local,after;
            if (!GetWindowRect(host,out box) || Hit(point,out local)!=host || !StillBound(host,box))
                throw new LiveFailure("point");
            EnsureUncovered(host,point);
            Confirm();
            // Confirm can run application code or block while the layout
            // changes. Keep the old preflight as well as a bounded final check.
            Action revalidate=delegate {
                // Re-read the toggle state after both approval and traversal.
                // Pressing an already changed control could reverse the action.
                uint pid;
                object pattern;
                if (DesktopNative.GetWindowThreadProcessId(window,out pid)==0 || !ProviderBranch(node,pid,host))
                    throw new LiveFailure("stale");
                var current=Describe(node,pid,AutomationClient(host),null,out pattern);
                if (current==null) throw new LiveFailure("stale");
                current.Host=host;
                if (!item.Same(current)) throw new LiveFailure("stale");
                EnsureUncovered(host,point);
                if (item.ListedAt<=0 || Stopwatch.GetTimestamp()-item.ListedAt>30L*Stopwatch.Frequency)
                    throw new LiveFailure("stale");
                if (!StillBound(host,box) || Hit(point,out after)!=host || local!=after)
                    throw new LiveFailure("point");
            };
            CheckLogicalTarget(host,new[]{point},item,node);
            revalidate();
            if (application.QtWidgets)
            {
                if (!ClientDrawing()) throw new LiveFailure("point");
                var proof=ManagedFrames.WidgetButton(desktop,window,application.PrimaryPid,local);
                if (proof=="stale") throw new LiveFailure("point");
                var row=Wire.Decode(proof);
                AgentProtocol.Keys(row,"ticket","label","checked","selection");
                if (!LiveCommon.IsId(item.ButtonSelection) || !Equals(row["selection"],item.ButtonSelection))
                    throw new LiveFailure("stale");
                string token=AgentProtocol.Text(row["ticket"],32);
                if (!LiveCommon.IsId(token) || AgentProtocol.Text(row["label"],119)!=item.Label.Trim() ||
                    (AgentProtocol.Flag(row["checked"]) ? "已选中" : "未选中")!=item.Value)
                    throw new LiveFailure("stale");
                // Both handshakes run on the Qt event loop. Re-read the
                // provider identity after approval. The application checks
                // the exact object, its state, name, peers and hit before click.
                var result=ManagedFrames.WidgetButton(desktop,window,application.PrimaryPid,local,token,delegate {
                    long started=Stopwatch.GetTimestamp();
                    Confirm();
                    revalidate();
                    if (!PressFresh(item.ListedAt,started,Stopwatch.GetTimestamp())) throw new LiveFailure("stale");
                });
                if (result=="stale") throw new LiveFailure("point");
                if (result!="queued") throw new LiveFailure("result");
                return;
            }
            // With unmodified Qt, a complete UIA sibling walk can take
            // longer than the 200 ms grant window. Keep the full preflight.
            // Enumerate the same HWND in batches on both sides of consent.
            // Match the Qt object itself, not the ordinal in the UIA bridge.
            var before=QtPressCheck.Validate(item,null);
            var finalCheck=Stopwatch.GetTimestamp();
            Confirm();
            if (!PressFresh(item.ListedAt,finalCheck,Stopwatch.GetTimestamp())) throw new LiveFailure("stale");
            revalidate();
            QtPressCheck.Validate(item,before);
            revalidate();
            if (!StillBound(host,box) || !PressFresh(item.ListedAt,finalCheck,Stopwatch.GetTimestamp()))
                throw new LiveFailure("stale");
            ButtonStroke(host,box,0x201,local,local);
        }

        // A containing rectangle is insufficient: a sibling overlay with a
        // matching rectangle need not be a parent of this specific element.
        private bool IsContainerOf(AutomationElement candidate,AutomationElement target,
            AutomationElement root,TreeWalker walker)
        {
            var type=candidate.Current.ControlType;
            if (type!=ControlType.Pane && type!=ControlType.ToolBar &&
                type!=ControlType.Group && type!=ControlType.Custom &&
                type!=ControlType.Tab && type!=ControlType.TabItem &&
                !(application.QtWidgets && type==ControlType.Button &&
                    QtPanel(window,candidate,AutomationClient(window)))) return false;
            for (int i=0;i<24;i++)
            {
                target=walker.GetParent(target);
                if (target==null || Automation.Compare(target,root) || target.Current.ProcessId!=root.Current.ProcessId ||
                    target.Current.IsPassword) return false;
                if (Automation.Compare(target,candidate)) return true;
            }
            return false;
        }

        internal static bool PressFresh(long listed,long finalCheck,long now)
        {
            return listed>0 && listed<=finalCheck && finalCheck<=now &&
                now-listed<=30L*Stopwatch.Frequency && now-finalCheck<=Stopwatch.Frequency/5;
        }

        internal sealed class PressProof
        {
            private int labels,targets;
            private bool blocked;
            internal void Observe(bool sameLabel,bool isTarget,bool hit,bool ancestor)
            {
                if (sameLabel) labels++;
                if (isTarget) targets++;
                if (isTarget && (!hit || !sameLabel) || hit && !isTarget && !ancestor) blocked=true;
            }
            internal bool Unique { get { return !blocked && labels==1 && targets==1; } }
        }

        // Enumerate only this task's private desktop, including popups too
        // small to show in the regular window chooser. Fail on ambiguity.
        private bool QtSurroundingWindow(IntPtr host,IntPtr other,bool modal,Rect shadow)
        {
            if (!application.QtWidgets || !Own(other)) return false;
            uint owner,root;
            uint thread=DesktopNative.GetWindowThreadProcessId(other,out owner);
            if (thread==0 || owner!=application.PrimaryPid) return false;
            if (modal && ClassOf(other)=="SysShadow" &&
                thread==DesktopNative.GetWindowThreadProcessId(host,out root) && root==owner &&
                (ClassLong(host,-26)&0x20000)!=0 && (GetWindowLong(other,-20)&0x800A0)==0x800A0)
            {
                // This window must be a small transparent layered decoration
                // of the actual, Qt-confirmed popup, not just a class-name match.
                Rect popup;
                return GetWindowRect(host,out popup) &&
                    shadow.Left==popup.Left && shadow.Top==popup.Top &&
                    shadow.Right>popup.Right && shadow.Right-popup.Right<=24 &&
                    shadow.Right-popup.Right==shadow.Bottom-popup.Bottom;
            }
            if (IsWindowEnabled(other)) return false;
            if (modal && ClassOf(other).StartsWith("Qt",StringComparison.Ordinal)) return true;
            // EnumDesktopWindows on a noninteractive station can put the
            // disabled owner before its own enabled modal child. Only an
            // explicit, same-process GW_OWNER chain qualifies.
            for (int i=0;i<16;i++)
            {
                host=GetWindow(host,4);
                uint pid;
                if (host==IntPtr.Zero || DesktopNative.GetWindowThreadProcessId(host,out pid)==0 ||
                    pid!=application.PrimaryPid) return false;
                if (host==other) return true;
            }
            return false;
        }

        // A modeless task window may overlap the main window behind it.
        // EnumDesktopWindows alone gives no ordering guarantee. Require a
        // matching, bounded bidirectional Z-order chain as well, on the
        // same private-station Qt GUI thread. Never dispatch by screen point.
        private bool LowerQtWindow(IntPtr host,IntPtr other)
        {
            if (!application.QtWidgets || !Own(other) || !ClassOf(other).StartsWith("Qt",StringComparison.Ordinal) ||
                !IsWindowEnabled(other)) return false;
            uint a,b;
            uint source=DesktopNative.GetWindowThreadProcessId(host,out a);
            if (source==0 || source!=DesktopNative.GetWindowThreadProcessId(other,out b) ||
                a!=b || a!=application.PrimaryPid) return false;
            for (int i=0;i<64;i++)
            {
                var previous=GetWindow(other,3); // GW_HWNDPREV is immediately above.
                if (previous==IntPtr.Zero || GetWindow(previous,2)!=other) return false;
                if (previous==host) return true;
                other=previous;
            }
            return false;
        }

        private void EnsureUncovered(IntPtr host,Point point,bool modal=false)
        {
            application.VerifyDesktop();
            IntPtr desk=DesktopNative.GetThreadDesktop(DesktopNative.GetCurrentThreadId());
            int visited=0;
            bool found=false;
            if (desk==IntPtr.Zero || !EnumDesktopWindows(desk,delegate(IntPtr h,IntPtr ignored)
            {
                if (++visited>256) return false;
                if (h==host) { found=true; return true; }
                if (!VisibleInTask(h) || IsIconic(h)) return true;
                Rect bounds;
                return GetWindowRect(h,out bounds) && (!Contains(bounds,point) ||
                    QtSurroundingWindow(host,h,modal,bounds) || (found && LowerQtWindow(host,h)));
            },IntPtr.Zero) || !found) throw new LiveFailure("point");
        }
    }
}
