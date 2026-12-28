using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // Only windows in this task's exact job, under the selected account. No global HWND
    // lookup, desktop capture, foreground change, clipboard or system input.
    internal sealed partial class NativeSurface : ILiveSurface
    {
        private readonly string desktop, mark = "LightSpace." + Guid.NewGuid().ToString("N");
        private IntPtr window;
        private int disposed;
        internal Action Confirm;

        // Only use after a state-changing message was already sent.
        private void ConfirmNextStep()
        {
            try { Confirm(); }
            catch (LiveFailure denied)
            {
                if (denied.Code=="expired") throw new LiveFailure("partial");
                throw;
            }
        }
        private readonly Dictionary<string, Element> controls = new Dictionary<string, Element>();
        private readonly HashSet<IntPtr> tagged = new HashSet<IntPtr>();
        private sealed class Element
        {
            internal Accessible Access;
            internal Rect? ObservedBounds;
            internal Choices Options;
            internal int OptionIndex;
            internal string State;
            internal IntPtr Handle;
            internal string Class, Action, Caption, DocumentTitle;
            internal DialogLabel Label;
            internal int Style, Id;
        }

        [StructLayout(LayoutKind.Sequential)] private struct Rect { internal int Left, Top, Right, Bottom; }
        private delegate bool Visit(IntPtr hwnd, IntPtr state);
        [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(IntPtr desk, Visit visitor, IntPtr data);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, Visit visitor, IntPtr data);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr h, out Rect rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr h, ref Point p);

        // Client drawing may be advertised by a cooperating GUI on a private
        // station only. The property never grants access: Read verifies the
        // exact server PID and all ordinary job/window and frame checks apply.
        private bool ClientDrawing()
        {
            return application.DrawForms || !application.Local && Tagged(window) &&
                GetProp(window,"LightSpace.ClientPixels.1")==new IntPtr(1);
        }

        private bool FrameBounds(out Rect area)
        {
            if (!ClientDrawing()) return GetWindowRect(window, out area);
            var origin = new Point();
            if (!GetClientRect(window,out area) || !ClientToScreen(window,ref origin)) return false;
            area.Left += origin.X; area.Right += origin.X;
            area.Top += origin.Y; area.Bottom += origin.Y;
            return true;
        }

        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, int relation);
        [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
        [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowLong(IntPtr hwnd, int id);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder result, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(IntPtr hwnd, string key, IntPtr marker);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr hwnd, string key);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr RemoveProp(IntPtr hwnd, string key);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(
            IntPtr hwnd, uint message, IntPtr wParam, StringBuilder lParam, uint flags, uint ms, out IntPtr result);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(
            IntPtr hwnd, uint message, IntPtr wParam, string lParam, uint flags, uint ms, out IntPtr result);

        private bool Own(IntPtr hwnd)
        {
            uint actual;
            return hwnd != IntPtr.Zero && DesktopNative.GetWindowThreadProcessId(hwnd, out actual) != 0 &&
                application.Own(actual);
        }
        private bool Tag(IntPtr hwnd)
        {
            if (!Own(hwnd) || !SetProp(hwnd, mark, new IntPtr(1))) return false;
            tagged.Add(hwnd);
            return true;
        }
        private bool Tagged(IntPtr hwnd) { return Own(hwnd) && GetProp(hwnd, mark) == new IntPtr(1); }
        private void Clear()
        {
            controls.Clear();
            keyTargets.Clear();
            menuTargets.Clear();
            foreach (var h in tagged) if (h != window && Tagged(h)) RemoveProp(h, mark);
            tagged.Clear();
            if (window != IntPtr.Zero) tagged.Add(window);
        }

        public bool Valid
        {
            get
            {
                if (Volatile.Read(ref disposed) != 0) return false;
                return application.Valid;
            }
        }

        private void Check()
        {
            if (!Valid || !Tagged(window) || !VisibleInTask(window) || IsIconic(window))
                throw new LiveFailure("choose_window");
        }

        private static string ClassOf(IntPtr h)
        {
            var sb = new StringBuilder(256);
            return GetClassName(h, sb, sb.Capacity) > 0 ? sb.ToString() : "";
        }

        private static string TextOf(IntPtr h, int size)
        {
            var sb = new StringBuilder(size + 1);
            IntPtr result;
            if (SendMessageTimeout(h, 13, new IntPtr(sb.Capacity), sb, 0x23, 400, out result) == IntPtr.Zero)
                throw new LiveFailure("timeout");
            return LiveCommon.Clip(sb.ToString(), size);
        }

        private static bool TypeIs(string name, string type)
        {
            return String.Equals(name, type, StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("WindowsForms10." + type + ".", StringComparison.OrdinalIgnoreCase);
        }

        private static bool Edit(string name)
        {
            return name=="AkelEditW" || TypeIs(name, "Edit") || TypeIs(name, "RichEdit20W") || TypeIs(name, "RichEdit50W") || TypeIs(name, "RichEdit20A");
        }

        private static bool PlainEdit(IntPtr h, int style)
        {
            // Check the current masking character as well as ES_PASSWORD. A
            // control may enable masking after it was created. Fail closed.
            IntPtr mask;
            return (style & 0x20) == 0 &&
                SendMessageTimeout(h, 0xd2, IntPtr.Zero, (string)null, 0x23, 400, out mask) != IntPtr.Zero &&
                mask == IntPtr.Zero;
        }

        private static bool EligibleButton(string name, int style)
        {
            int kind = style & 15;
            return TypeIs(name, "Button") && (kind <= 6 || kind == 9 || kind == 11 || kind == 12 || kind == 13 || kind == 14 || kind == 15);
        }

        // Native child enumeration is flat. Do not cross an edit subtree
        // (including custom masked fields) or a disabled parent when binding.
        private bool EnabledControl(IntPtr h)
        {
            return Inspectable(h,true);
        }

        private bool Inspectable(IntPtr h,bool requireEnabled)
        {
            if (requireEnabled && !IsWindowEnabled(window) || !IsChild(window,h) || !VisibleInTask(h)) return false;
            var parent=h;
            for (int depth=0; depth<64; depth++)
            {
                if (parent==IntPtr.Zero || !Own(parent) || requireEnabled && !IsWindowEnabled(parent)) return false;
                if (parent==window) return true;
                string name=ClassOf(parent);
                if (name.Length==0 || name.IndexOf("password",StringComparison.OrdinalIgnoreCase)>=0 ||
                    parent!=h && Edit(name)) return false;
                parent=GetAncestor(parent,1);
            }
            return false;
        }

        public Map Inspect(int offset)
        {
            Check();
            Clear();
            var items = new List<Map>();
            var hosts = new List<IntPtr>();
            var labels = new List<DialogLabel>();
            bool dialog=!readOnly && ClassOf(window)=="#32770";
            var text = new StringBuilder();
            bool limited = false;
            string title = TextOf(window, 160), label = "";
            Exception error = null;
            int visits = 0;
            var limit = Stopwatch.StartNew();
            EnumChildWindows(window, delegate(IntPtr h, IntPtr ignored)
            {
                try
                {
                    if (items.Count >= LiveCommon.MaxControls || ++visits > 600 || text.Length >= 480000 || limit.ElapsedMilliseconds > 2800)
                    { limited = true; return false; }
                    if (!Inspectable(h,false)) return true;
                    string type = ClassOf(h);
                    int style = GetWindowLong(h, -16);
                    if (!readOnly && EmbeddedProvider(type))
                    {
                        if (EnabledControl(h)) hosts.Add(h);
                        label="";
                        return true;
                    }
                    if (!readOnly && SimpleChoices(type,style))
                    {
                        if (EnabledControl(h) && !AddChoices(h,type,style,items,text,limit)) limited=true;
                        label="";
                        return true;
                    }
                    if (readOnly && type=="AkelEditW") { label=""; return true; }
                    bool edit = Edit(type);
                    if (edit && !PlainEdit(h, style)) { label = ""; return true; }
                    bool button = EligibleButton(type, style);
                    if (!edit && !button && !TypeIs(type, "Static")) return true;
                    string value = TextOf(h, edit ? 32000 : 512);
                    if (edit && (!Own(h) || !PlainEdit(h, GetWindowLong(h, -16)))) { label = ""; return true; }
                    if (value.Length == (edit ? 32000 : 512)) limited = true;
                    if (!String.IsNullOrWhiteSpace(value)) text.AppendLine(value);
                    if (!edit && !button)
                    {
                        Rect bounds;
                        label = value;
                        if (dialog && value.Length<=120 && (value.TrimEnd().EndsWith(":",StringComparison.Ordinal) ||
                            value.TrimEnd().EndsWith("：",StringComparison.Ordinal)) &&
                            GetAncestor(h,1)==window && GetWindowRect(h,out bounds) && bounds.Right>bounds.Left && bounds.Bottom>bounds.Top)
                            labels.Add(new DialogLabel { Handle=h, Text=value, Bounds=bounds });
                        return true;
                    }
                    if (type=="AkelEditW" && !WritableDocument(h,title,value)) { label=""; return true; }
                    string caption = edit ? (String.IsNullOrWhiteSpace(label) ? "文本框" : label) : value;
                    label = "";
                    if (!EnabledControl(h) || edit && (style & 0x800) != 0 || !Tag(h)) return true;
                    string id = Guid.NewGuid().ToString("N");
                    string action = edit ? "set_text" : "invoke";
                    string role="text";
                    string state=edit ? "" : ButtonState(h,style,out role);
                    if (state.Length!=0) text.AppendLine(state);
                    controls.Add(id, new Element { Handle = h, Class = type, Action = action, Caption = value,
                        Style = style, Id = GetDlgCtrlID(h), State=state, DocumentTitle=title });
                    items.Add(new Map { { "control_id", id }, { "action", action }, { "role", role },
                        { "name", LiveCommon.Clip(caption.Replace("&","").Trim(), 120) }, { "value", edit ? LiveCommon.Clip(value, 200) : state } });
                    return true;
                }
                catch (Exception ex) { error = ex; return false; }
            }, IntPtr.Zero);
            if (error != null) throw error;
            Check();
            if (!readOnly)
            {
                LabelFields(items,labels);
                // A native label is not evidence that the whole client area is
                // native. Embedded providers may be missing from the root view.
                hosts.Add(window);
                foreach(var host in hosts)
                {
                    // A Qt menu can keep the provider busy until the popup closes.
                    // Keep native inspection and frame access available instead of
                    // deadlocking the command channel against the outstanding call.
                    if (pendingInvoke!=null && pendingInvoke.IsAlive) { limited=true; break; }
                    if (limit.ElapsedMilliseconds>=3000 || items.Count>=LiveCommon.MaxControls ||
                        text.Length>=460000) { limited=true; break; }
                    int saved=items.Count, length=text.Length;
                    try
                    {
                        if (host!=window && (!Own(host) || !IsChild(window,host) || !Tag(host))) { limited=true; continue; }
                        if (!ScanAccessible(host,items,text,null,null,limit)) limited=true;
                    }
                    catch (Exception)
                    {
                        // An unavailable provider must not erase valid native controls.
                        for (int i=saved;i<items.Count;i++) controls.Remove((string)items[i]["control_id"]);
                        items.RemoveRange(saved,items.Count-saved);
                        text.Length=length;
                        limited=true;
                    }
                    Check();
                }
            }
            string all = LiveCommon.Clip(text.ToString(), 500000);
            if (offset < 0 || offset > all.Length || offset < all.Length && Char.IsLowSurrogate(all[offset])) throw new LiveFailure("stale");
            string part = LiveCommon.Clip(all.Substring(offset), LiveCommon.MaxText);
            int end = offset + part.Length;
            var response = new Map { { "site", "后台应用" }, { "title", title }, { "text", part }, { "controls", items.ToArray() },
                { "nextOffset", end < all.Length ? (int?)end : null }, { "truncated", limited || text.Length > all.Length } };
            DescribeLayout(response,items);
            return response;
        }

        public void Act(string id, string action, string text)
        {
            Disarm();
            Check();
            if (readOnly) throw new LiveFailure("scope");
            Element element;
            if (!controls.TryGetValue(id, out element) || element.Action != action) throw new LiveFailure("stale");
            LiveCommon.CheckText(text);
            controls.Clear();
            keyTargets.Clear();
            menuTargets.Clear();
            if (element.Options!=null)
            {
                if (action!="invoke" || text.Length!=0) throw new LiveFailure("unsupported");
                SelectChoice(element);
                return;
            }
            if (element.Access != null)
            {
                if (action=="invoke" && text.Length!=0) throw new LiveFailure("unsupported");
                ActAccessible(element.Access,text);
                return;
            }
            var h = element.Handle;
            if (!Tagged(h) || !EnabledControl(h) ||
                ClassOf(h) != element.Class || GetWindowLong(h, -16) != element.Style || GetDlgCtrlID(h) != element.Id ||
                action == "set_text" && !PlainEdit(h, element.Style) ||
                TextOf(h, action == "invoke" ? 512 : 32000) != element.Caption || !Tagged(h))
                throw new LiveFailure("stale");
            IntPtr result;
            // BM_CLICK / WM_SETTEXT are sent only to the bound control. Neither
            // operation generates system input or calls a focus API.
            if (action == "invoke")
            {
                if (!EligibleButton(element.Class, element.Style) || text.Length != 0) throw new LiveFailure("unsupported");
                string role;
                if (element.State.Length!=0 && ButtonState(h,element.Style,out role)!=element.State)
                    throw new LiveFailure("stale");
                Confirm();
                if (!Tagged(h) || !EnabledControl(h) || ClassOf(h)!=element.Class ||
                    GetWindowLong(h,-16)!=element.Style || GetDlgCtrlID(h)!=element.Id ||
                    TextOf(h,512)!=element.Caption || element.State.Length!=0 && ButtonState(h,element.Style,out role)!=element.State)
                    throw new LiveFailure("stale");
                Confirm();
                if (!Tagged(h) || !EnabledControl(h) || !SameControlLocation(element)) throw new LiveFailure("stale");
                if (SendMessageTimeout(h, 0xF5, IntPtr.Zero, (string)null, 0x23, 1200, out result) == IntPtr.Zero)
                    throw new LiveFailure("result");
                if (element.State.Length!=0)
                {
                    if (!Tagged(h)) throw new LiveFailure("result");
                    string updated=ButtonState(h,element.Style,out role);
                    if (updated=="" || (role=="option" ? updated!=Selected : updated==element.State))
                        throw new LiveFailure("result");
                }
                // A delivered button message is not proof of its application-specific effect.
                return;
            }
            if (action != "set_text" || !Edit(element.Class) || (element.Style & 0x820) != 0 ||
                !PlainEdit(h, GetWindowLong(h,-16))) throw new LiveFailure("unsupported");
            Confirm();
            if (!Tagged(h) || !EnabledControl(h) || ClassOf(h)!=element.Class || GetWindowLong(h,-16)!=element.Style ||
                GetDlgCtrlID(h)!=element.Id || !PlainEdit(h,GetWindowLong(h,-16)) || TextOf(h,32000)!=element.Caption ||
                !PlainEdit(h,GetWindowLong(h,-16)) || !SameField(element)) throw new LiveFailure("stale");
            Confirm();
            if (!Tagged(h) || !EnabledControl(h) || !SameControlLocation(element)) throw new LiveFailure("stale");
            if (element.Class=="AkelEditW" && text==element.Caption) return;
            if (SendMessageTimeout(h, 12, IntPtr.Zero, text, 0x23, 1100, out result) == IntPtr.Zero || result == IntPtr.Zero ||
                !Tagged(h) || TextOf(h, 32000).Replace("\r\n","\n") != text.Replace("\r\n","\n")) throw new LiveFailure("result");
            // AkelEdit's WM_SETTEXT can reset its dirty flag. Save then leaves
            // the old file unchanged. Keep the change in the application only:
            // writing to disk remains a separate, explicitly authorized action.
            if (element.Class=="AkelEditW" && text!=element.Caption)
            {
                int modified;
                ConfirmNextStep();
                if (!Tagged(h) || !EnabledControl(h) || !SameControlLocation(element) ||
                    ClassOf(h)!=element.Class || !PlainEdit(h,GetWindowLong(h,-16)) ||
                    TextOf(h,32000).Replace("\r\n","\n")!=text.Replace("\r\n","\n"))
                    throw new LiveFailure("result");
                ConfirmNextStep();
                if (!Tagged(h) || !IntegerMessage(h,0xb9,1,out modified) ||
                    !IntegerMessage(h,0xb8,0,out modified) || modified==0) throw new LiveFailure("result");
            }
        }

        private bool ClientPixels(Rect frame,out Rectangle pixels)
        {
            pixels=Rectangle.Empty;
            Rect client;
            var origin=Point.Empty;
            if (!GetClientRect(window,out client) || !ClientToScreen(window,ref origin)) return false;
            pixels=new Rectangle(origin.X-frame.Left,origin.Y-frame.Top,client.Right-client.Left,client.Bottom-client.Top);
            return pixels.Width>=8 && pixels.Height>=8 &&
                new Rectangle(0,0,frame.Right-frame.Left,frame.Bottom-frame.Top).Contains(pixels);
        }

        private static bool Painted(Bitmap bmp,Rectangle client)
        {
            // PrintWindow can return TRUE without painting any client pixels.
            // Even a real caption, border and resize handles are not evidence
            // that the app painted its content. Only sample inside the client.
            var colors = new HashSet<int>();
            int unchanged = 0, count = 0;
            int dx=Math.Min(4,client.Width/8),dy=Math.Min(4,client.Height/8);
            for (int y=client.Top+dy; y<client.Bottom-dy; y+=Math.Max(1,client.Height/160))
            for (int x=client.Left+dx; x<client.Right-dx; x+=Math.Max(1,client.Width/160))
            {
                int rgb = bmp.GetPixel(x,y).ToArgb() & 0xFFFFFF;
                if (rgb == 0xff00fb) unchanged++;
                else if (colors.Count < 8) colors.Add(rgb);
                count++;
            }
            return count > 0 && colors.Count >= 3 && unchanged * 20 < count;
        }

        public Bitmap Capture()
        {
            for (int i = 0; i < 4; i++)
            {
                if (i > 0) Thread.Sleep(65);
                Check();
                Rect r;
                if (!FrameBounds(out r)) throw new LiveFailure("window");
                int w = r.Right - r.Left, h = r.Bottom - r.Top;
                if (w < 20 || h < 20 || w > 4096 || h > 4096 || w * h > 2200000) throw new LiveFailure("pixels");
                if (ClientDrawing())
                {
                    var drawn = ManagedFrames.Read(desktop, window, new Size(w,h));
                    try
                    {
                        Check();
                        Rect updated;
                        if (!ClientDrawing() || !FrameBounds(out updated) || !SameRect(r,updated) ||
                            !Painted(drawn,new Rectangle(Point.Empty,drawn.Size))) throw new LiveFailure("pixels");
                        return drawn;
                    }
                    catch { drawn.Dispose(); throw; }
                }
                Rectangle content;
                if (!ClientPixels(r,out content)) continue;
                var frame = new Bitmap(w, h, PixelFormat.Format32bppRgb);
                try
                {
                    bool ok;
                    using (var graphics = Graphics.FromImage(frame))
                    {
                        graphics.Clear(Color.FromArgb(255,0,251));
                        var dc = graphics.GetHdc();
                        try { ok = DesktopNative.PrintWindow(window, dc, i % 2 == 0 ? 2u : 0u); }
                        finally { graphics.ReleaseHdc(dc); }
                    }
                    Check();
                    Rect after;
                    Rectangle updated;
                    if (!ok || ClientDrawing() || !GetWindowRect(window,out after) || !SameRect(r,after) ||
                        !ClientPixels(after,out updated) || content!=updated || !Painted(frame,content)) continue;
                    Bitmap valid = frame;
                    frame = null;
                    return valid;
                }
                finally { if (frame != null) frame.Dispose(); }
            }
            throw new LiveFailure("pixels");
        }

        public void Open(int index) { throw new LiveFailure("unsupported"); }
        public int Scroll(int percent) { throw new LiveFailure("unsupported"); }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            Disarm();
            Clear();
            ClearWindows();
            ForgetNumbers(true);
            if (Tagged(window)) RemoveProp(window, mark);
        }
    }
}
