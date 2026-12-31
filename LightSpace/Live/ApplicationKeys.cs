using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // Inspect temporary, application-owned targets. No active-window lookup,
    // thread input attachment, keyboard-state mutation, system input or clipboard.
    internal sealed partial class NativeSurface
    {
        private sealed class KeyTarget
        {
            internal IntPtr Window, Handle;
            internal int Style, Id, Start, End;
            internal Rect Bounds;
            internal string Class, Role, Content, WidgetKey, DocumentTitle;
            internal string[] Keys;
            internal readonly Stopwatch Age=Stopwatch.StartNew();
        }

        private readonly Dictionary<string,KeyTarget> keyTargets = new Dictionary<string,KeyTarget>();
        private static readonly string[] Editing = { "left","right","home","end","ctrl+a","ctrl+home","ctrl+end",
            "shift+home","shift+end","backspace","delete","insert_text",
            "shift+left","shift+right","ctrl+left","ctrl+right","ctrl+shift+left","ctrl+shift+right",
            "ctrl+shift+home","ctrl+shift+end","ctrl+backspace","ctrl+delete" };
        private static readonly Dictionary<string,int> Navigation = new Dictionary<string,int> {
            {"left",37},{"right",39},{"up",38},{"down",40},{"home",36},{"end",35},
            {"page_up",33},{"page_down",34},{"enter",13},{"escape",27},{"space",32},{"tab",9}
        };

        [DllImport("user32.dll",EntryPoint="MapVirtualKeyW")]
        private static extern uint ScanCode(uint code, uint mapType);

        private static bool AtomicBoundary(string s,int offset)
        {
            return offset>=0 && offset<=s.Length &&
                (offset==s.Length || !Char.IsLowSurrogate(s[offset])) &&
                !(offset>0 && offset<s.Length && s[offset-1]=='\r' && s[offset]=='\n');
        }

        // EM_GETSEL packs two UTF-16 offsets for selections shorter than 64K.
        // Refuse truncation, ambiguous lengths and incompatible rich text offsets.
        private static bool EditSnapshot(IntPtr h,int style,out string content,out int a,out int b)
        {
            content=null;
            a=b=0;
            IntPtr length, selection;
            if ((style&0x820)!=0 || !PlainEdit(h,style) ||
                SendMessageTimeout(h,14,IntPtr.Zero,IntPtr.Zero,0x23,350,out length)==IntPtr.Zero ||
                length.ToInt64()<0 || length.ToInt64()>32000) return false;
            content=TextOf(h,32001);
            if (content.Length!=length.ToInt64() || !PlainEdit(h,GetWindowLong(h,-16)) ||
                SendMessageTimeout(h,0xb0,IntPtr.Zero,IntPtr.Zero,0x23,350,out selection)==IntPtr.Zero) return false;
            a=(int)(selection.ToInt64()&0xffff);
            b=(int)((selection.ToInt64()>>16)&0xffff);
            return a<=b && AtomicBoundary(content,a) && AtomicBoundary(content,b);
        }

        private static bool AcceptNavigation(IntPtr h,string type)
        {
            // Restrict unknown HWNDs to leaf canvases with a non-editable
            // accessibility provider. Never send text to these targets.
            if (TypeIs(type,"ListBox") || TypeIs(type,"SysTreeView32") || TypeIs(type,"SysListView32") ||
                TypeIs(type,"SysTabControl32") || TypeIs(type,"msctls_trackbar32")) return true;
            if (GetWindow(h,5)!=IntPtr.Zero || TypeIs(type,"Button") || TypeIs(type,"Static") ||
                Edit(type) || type.IndexOf("password",StringComparison.OrdinalIgnoreCase)>=0) return false;
            try
            {
                uint pid;
                var root=AutomationElement.FromHandle(h);
                if (root==null || DesktopNative.GetWindowThreadProcessId(h,out pid)==0 ||
                    root.Current.ProcessId!=pid || root.Current.NativeWindowHandle!=h.ToInt32() ||
                    !Readable(root) || !root.Current.IsEnabled ||
                    (root.Current.ControlType!=ControlType.Pane && root.Current.ControlType!=ControlType.Custom &&
                     root.Current.ControlType!=ControlType.Image)) return false;
                object pattern;
                return !root.TryGetCurrentPattern(ValuePattern.Pattern,out pattern) &&
                    TreeWalker.ControlViewWalker.GetFirstChild(root)==null;
            }
            catch (Exception) { return false; }
        }

        private bool StableKeyTarget(KeyTarget t)
        {
            var h=t.Handle;
            return t.Age.ElapsedMilliseconds<=60000 && t.Window==window && EnabledControl(h) &&
                StillBound(h,t.Bounds) && ClassOf(h)==t.Class && GetWindowLong(h,-16)==t.Style &&
                GetDlgCtrlID(h)==t.Id && VisibleInTask(window);
        }

        private void RecheckKey(KeyTarget t)
        {
            if (!SameWindowTitle(t.DocumentTitle) || !StableKeyTarget(t)) throw new LiveFailure("key_target");
            string current;
            int a,b;
            if (t.Role=="text" ? !EditSnapshot(t.Handle,t.Style,out current,out a,out b) ||
                current!=t.Content || a!=t.Start || b!=t.End : !AcceptNavigation(t.Handle,t.Class))
                throw new LiveFailure("key_target");
            if (!SameWindowTitle(t.DocumentTitle) || !StableKeyTarget(t)) throw new LiveFailure("key_target");
        }

        internal Map[] ListKeyTargets()
        {
            Check();
            if (readOnly) throw new LiveFailure("scope");
            Clear();
            keyTargets.Clear();
            Rect origin;
            if (!FrameBounds(out origin)) throw new LiveFailure("frame_bounds");
            if (application.QtWidgets) return WidgetKeyTargets(origin);
            string title=SelectionTitle(window);
            var results=new List<Map>();
            var watch=Stopwatch.StartNew();
            string label="";
            int visited=0;
            EnumChildWindows(window,delegate(IntPtr h,IntPtr unused) {
                if (++visited>400 || results.Count>=48 || watch.ElapsedMilliseconds>2600) return false;
                try
                {
                    if (!EnabledControl(h)) { label=""; return true; }
                    string type=ClassOf(h);
                    if (TypeIs(type,"Static")) { label=TextOf(h,120); return true; }
                    string caption=label;
                    label="";
                    if (type.Length==0 || !IsWindowEnabled(h)) return true;
                    var t=new KeyTarget { Window=window, Handle=h, Class=type, DocumentTitle=title,
                        Style=GetWindowLong(h,-16), Id=GetDlgCtrlID(h) };
                    if (!GetWindowRect(h,out t.Bounds) || t.Bounds.Right<=t.Bounds.Left ||
                        t.Bounds.Bottom<=t.Bounds.Top) return true;
                    if (TypeIs(type,"Edit"))
                    {
                        if (!EditSnapshot(h,t.Style,out t.Content,out t.Start,out t.End)) return true;
                        t.Role="text";
                        t.Keys=(t.Style&4)!=0 ? Editing.Concat(new[]{"enter"}).ToArray() : Editing;
                    }
                    else if (AcceptNavigation(h,type))
                    {
                        t.Role="navigation";
                        t.Keys=Navigation.Keys.ToArray();
                    }
                    else return true;
                    if (!Tag(h) || !StableKeyTarget(t)) return true;
                    long x=(long)t.Bounds.Left-origin.Left, y=(long)t.Bounds.Top-origin.Top;
                    long w=(long)t.Bounds.Right-t.Bounds.Left, height=(long)t.Bounds.Bottom-t.Bounds.Top;
                    if (x < -65536 || x>65536 || y < -65536 || y>65536 || w>65536 || height>65536) return true;
                    var token=Guid.NewGuid().ToString("N");
                    keyTargets.Add(token,t);
                    if (String.IsNullOrWhiteSpace(caption)) caption=t.Role=="text" ? "文本框" : "导航控件";
                    results.Add(new Map {
                        {"target_id",token},{"name",LiveCommon.Clip(caption,120)},{"role",t.Role},{"keys",t.Keys},
                        {"x",(int)x},{"y",(int)y},{"width",(int)w},{"height",(int)height},
                        {"preview",LiveCommon.Clip(t.Content ?? "",200)},
                        {"selection_start",t.Start},{"selection_end",t.End},{"length",t.Content==null ? 0 : t.Content.Length}
                    });
                }
                catch (LiveFailure) { label=""; }
                return true;
            },IntPtr.Zero);
            Check();
            if (!SameWindowTitle(title)) { keyTargets.Clear(); throw new LiveFailure("key_target"); }
            return results.ToArray();
        }

        // Treat an entire CRLF or a .NET text element as one unit.
        private static int Neighbor(string s,int pos,bool forward)
        {
            int previous=0;
            foreach(int i in StringInfo.ParseCombiningCharacters(s))
            {
                if (!AtomicBoundary(s,i)) continue;
                if (forward && i>pos) return i;
                if (i>=pos && !forward) break;
                previous=i;
            }
            return forward ? s.Length : previous;
        }

        // Deterministic Ctrl+arrow stops. Never request a control's private word
        // break procedure or alter thread keyboard state. Keep CRLF and .NET
        // text elements intact. A run of letters/digits (including CJK) and
        // underscores is one word; punctuation and symbols form separate runs.
        private static int WordClass(string text,int position)
        {
            if (Char.IsWhiteSpace(text,position)) return 0;
            if (Char.IsLetterOrDigit(text,position) || text[position]=='_') return 1;
            return 2;
        }

        private static int WordEdge(string s,int pos,bool forward)
        {
            if (s.Length==0) return 0;
            int[] stops=StringInfo.ParseCombiningCharacters(s).Where(p=>AtomicBoundary(s,p))
                .Concat(new[]{s.Length}).ToArray();
            int index=Array.BinarySearch(stops,pos);
            if (index<0) throw new LiveFailure("key");
            if (forward)
            {
                if (index==stops.Length-1) return pos;
                int group=WordClass(s,stops[index]);
                while (index<stops.Length-1 && WordClass(s,stops[index])==group) index++;
                while (index<stops.Length-1 && WordClass(s,stops[index])==0) index++;
            }
            else
            {
                while (index>0 && WordClass(s,stops[index-1])==0) index--;
                if (index==0) return 0;
                int group=WordClass(s,stops[index-1]);
                while (index>0 && WordClass(s,stops[index-1])==group) index--;
            }
            return stops[index];
        }

        private void EditKey(KeyTarget t,string key,string value)
        {
            int a=t.Start,b=t.End;
            string s=t.Content, replacement=null;
            bool backwards=false;
            int start=a==0 ? 0 : s.LastIndexOf('\n',a-1)+1;
            int end=s.IndexOfAny(new[]{'\r','\n'},b);
            if (end<0) end=s.Length;
            switch(key)
            {
                case "left": b=a=a!=b ? a : Neighbor(s,a,false); break;
                case "right": a=b=a!=b ? b : Neighbor(s,b,true); break;
                case "ctrl+a": a=0; b=s.Length; break;
                // EM_GETSEL reports sorted bounds, not which end holds the
                // caret. Shift always extends the named edge of a selection.
                case "shift+left": a=Neighbor(s,a,false); backwards=true; break;
                case "shift+right": b=Neighbor(s,b,true); break;
                case "ctrl+left": a=b=WordEdge(s,a,false); break;
                case "ctrl+right": a=b=WordEdge(s,b,true); break;
                case "ctrl+shift+left": a=WordEdge(s,a,false); backwards=true; break;
                case "ctrl+shift+right": b=WordEdge(s,b,true); break;
                case "ctrl+shift+home": a=0; backwards=true; break;
                case "ctrl+shift+end": b=s.Length; break;
                case "ctrl+backspace": if (a==b) a=WordEdge(s,a,false); replacement=""; break;
                case "ctrl+delete": if (a==b) b=WordEdge(s,b,true); replacement=""; break;
                case "ctrl+home": a=b=0; break;
                case "ctrl+end": a=b=s.Length; break;
                case "home": a=b=start; break;
                case "end": a=b=end; break;
                case "shift+home": a=start; backwards=true; break;
                case "shift+end": b=end; break;
                case "backspace": if (a==b) a=Neighbor(s,a,false); replacement=""; break;
                case "delete": if (a==b) b=Neighbor(s,b,true); replacement=""; break;
                case "enter": replacement="\r\n"; break;
                case "insert_text":
                    if (value.IndexOfAny(new[]{'\n','\r'})>=0 && (t.Style&4)==0) throw new LiveFailure("key");
                    replacement=value.Replace("\r\n","\n").Replace("\r","\n").Replace("\n","\r\n");
                    break;
                default: throw new LiveFailure("key");
            }
            if (!AtomicBoundary(s,a) || !AtomicBoundary(s,b) || a>b ||
                replacement!=null && s.Length-b+a+replacement.Length>32000) throw new LiveFailure("key");
            Confirm();
            RecheckKey(t);
            Confirm();
            RecheckKey(t);
            IntPtr result;
            if ((a!=t.Start || b!=t.End) && SendMessageTimeout(t.Handle,0xb1,
                new IntPtr(backwards ? b : a),new IntPtr(backwards ? a : b),0x23,500,out result)==IntPtr.Zero)
                throw new LiveFailure("result");
            bool adjusted=a!=t.Start || b!=t.End;
            if (adjusted || replacement==null) VerifyEdit(t,s,a,b);
            if (replacement!=null)
            {
                if (adjusted)
                {
                    ConfirmNextStep();
                    // The host may have rewritten the selection while the
                    // broker checked authorization. Do not replace new text.
                    VerifyEdit(t,s,a,b);
                    ConfirmNextStep();
                    if (!SameWindowTitle(t.DocumentTitle)) throw new LiveFailure("result");
                    VerifyEdit(t,s,a,b);
                }
                if (SendMessageTimeout(t.Handle,0xc2,new IntPtr(1),replacement,0x23,750,out result)==IntPtr.Zero)
                    throw new LiveFailure("result");
                int pos=a+replacement.Length;
                VerifyEdit(t,s.Substring(0,a)+replacement+s.Substring(b),pos,pos);
            }
        }

        private void VerifyEdit(KeyTarget t,string content,int start,int end)
        {
            int a,b;
            string actual;
            if (!StableKeyTarget(t) || !EditSnapshot(t.Handle,t.Style,out actual,out a,out b) ||
                content!=actual || a!=start || b!=end || !StableKeyTarget(t)) throw new LiveFailure("result");
        }

        internal bool AppKey(string id,string key,string value)
        {
            Check();
            KeyTarget t;
            if (readOnly || !Operation.ValidAppKey(key,value)) throw new LiveFailure("key");
            if (!keyTargets.TryGetValue(id,out t)) throw new LiveFailure("key_target");
            keyTargets.Clear();
            menuTargets.Clear();
            Disarm();
            controls.Clear();
            if (Array.IndexOf(t.Keys,key)<0) throw new LiveFailure("key");
            if (t.WidgetKey!=null) return ApplyWidgetKey(t,key,value);
            RecheckKey(t);
            if (t.Role=="text")
            {
                EditKey(t,key,value);
                return true;
            }
            int vk;
            if (!Navigation.TryGetValue(key,out vk)) throw new LiveFailure("key");
            int flags=1 | ((int)(ScanCode((uint)vk,0)&255)<<16) | (vk>=33 && vk<=40 ? 0x01000000 : 0);
            Confirm();
            if (!SameWindowTitle(t.DocumentTitle) || !StableKeyTarget(t)) throw new LiveFailure("key_target");
            IntPtr ignored;
            bool up=false;
            try
            {
                if (SendMessageTimeout(t.Handle,0x100,new IntPtr(vk),new IntPtr(flags),0x23,550,out ignored)==IntPtr.Zero)
                    throw new LiveFailure("result");
            }
            finally
            {
                up=StableKeyTarget(t) && SendMessageTimeout(t.Handle,0x101,new IntPtr(vk),
                    new IntPtr(flags|unchecked((int)0xC0000000)),0x23,550,out ignored)!=IntPtr.Zero;
            }
            if (!up) throw new LiveFailure("result");
            // Message delivery says nothing about an app-specific navigation effect.
            return false;
        }
    }

    internal sealed partial class RemoteSurface
    {
        internal Map[] KeyTargets()
        {
            var reply=Request(new Map {{"op","key_targets"}});
            AgentProtocol.Keys(reply,"ok","targets");
            return Array.ConvertAll(AgentProtocol.Items(reply["targets"],48),entry=>{
                var item=entry as Map;
                AgentProtocol.Keys(item,"target_id","name","role","keys","x","y","width","height","preview","selection_start","selection_end","length");
                AgentProtocol.Check(LiveCommon.IsId(item["target_id"] as string) &&
                    (Equals(item["role"],"text") || Equals(item["role"],"navigation")));
                AgentProtocol.Text(item["name"],120);
                AgentProtocol.Text(item["preview"],200);
                AgentProtocol.Number(item["x"],-65536,65536);
                AgentProtocol.Number(item["y"],-65536,65536);
                AgentProtocol.Number(item["width"],1,65536);
                AgentProtocol.Number(item["height"],1,65536);
                int length=AgentProtocol.Number(item["length"],0,32000);
                int start=AgentProtocol.Number(item["selection_start"],0,length);
                AgentProtocol.Number(item["selection_end"],start,length);
                var keys=AgentProtocol.Items(item["keys"],Operation.AppKeys.Length);
                AgentProtocol.Check(keys.Length>0 && keys.All(k=>Array.IndexOf(Operation.AppKeys,k as string)>=0));
                return item;
            });
        }

        internal bool AppKey(string id,string key,string value,Func<bool> confirm)
        {
            if (!LiveCommon.IsId(id) || !Operation.ValidAppKey(key,value)) throw new LiveFailure("key");
            var reply=Request(new Map {{"op","app_key"},{"target_id",id},{"key",key},{"value",value}},confirm);
            AgentProtocol.Keys(reply,"ok","verified");
            return AgentProtocol.Flag(reply["verified"]);
        }
    }
}
