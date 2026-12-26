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
    // Only the PID started with the worker on its private desktop. No global HWND
    // lookup, desktop capture, foreground change, clipboard or system input.
    internal sealed class NativeSurface : ILiveSurface
    {
        private readonly string desktop, mark = "LightSpace." + Guid.NewGuid().ToString("N");
        private readonly uint pid;
        private IntPtr window;
        private int disposed;
        private readonly Dictionary<string, Element> controls = new Dictionary<string, Element>();
        private readonly HashSet<IntPtr> tagged = new HashSet<IntPtr>();
        private sealed class Element
        {
            internal IntPtr Handle;
            internal string Class, Action, Caption;
            internal int Style, Id;
        }

        [StructLayout(LayoutKind.Sequential)] private struct Rect { internal int Left, Top, Right, Bottom; }
        private delegate bool Visit(IntPtr hwnd, IntPtr state);
        [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(IntPtr desk, Visit visitor, IntPtr data);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, Visit visitor, IntPtr data);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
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

        internal NativeSurface(string name, uint owner)
        {
            desktop = name;
            pid = owner;
            DesktopNative.VerifyDesktop(desktop);
            IntPtr desk = DesktopNative.GetThreadDesktop(DesktopNative.GetCurrentThreadId());
            if (desk == IntPtr.Zero) throw new LiveFailure("window");
            var elapsed = Stopwatch.StartNew();
            while (elapsed.ElapsedMilliseconds < 8000)
            {
                DesktopNative.EnsureNonInput(desk);
                long biggest = 0;
                IntPtr candidate = IntPtr.Zero;
                EnumDesktopWindows(desk, delegate(IntPtr h, IntPtr unused)
                {
                    Rect r;
                    if (!Own(h) || !IsWindowVisible(h) || IsIconic(h) || GetWindow(h, 4) != IntPtr.Zero ||
                        (GetWindowLong(h, -20) & 0x80) != 0 || !GetWindowRect(h, out r)) return true;
                    long area = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
                    if (area > biggest && area > 4096) { biggest = area; candidate = h; }
                    return true;
                }, IntPtr.Zero);
                if (candidate != IntPtr.Zero && candidate == window && Tag(window)) return;
                window = candidate;
                Thread.Sleep(100);
            }
            throw new LiveFailure("window");
        }

        private bool Own(IntPtr hwnd)
        {
            uint actual;
            return hwnd != IntPtr.Zero && DesktopNative.GetWindowThreadProcessId(hwnd, out actual) != 0 && actual == pid;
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
            foreach (var h in tagged) if (h != window && Tagged(h)) RemoveProp(h, mark);
            tagged.Clear();
            if (window != IntPtr.Zero) tagged.Add(window);
        }

        public bool Valid
        {
            get
            {
                if (Volatile.Read(ref disposed) != 0) return false;
                try { DesktopNative.VerifyDesktop(desktop); return Tagged(window); }
                catch { return false; }
            }
        }

        private void Check()
        {
            if (!Valid || !IsWindowVisible(window) || IsIconic(window)) throw new LiveFailure("window");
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
            return TypeIs(name, "Edit") || TypeIs(name, "RichEdit20W") || TypeIs(name, "RichEdit50W") || TypeIs(name, "RichEdit20A");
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

        public Map Inspect(int offset)
        {
            Check();
            Clear();
            var items = new List<Map>();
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
                    if (!Own(h) || !IsChild(window, h) || !IsWindowVisible(h)) return true;
                    string type = ClassOf(h);
                    int style = GetWindowLong(h, -16);
                    bool edit = Edit(type);
                    if (edit && !PlainEdit(h, style)) { label = ""; return true; }
                    bool button = EligibleButton(type, style);
                    if (!edit && !button && !TypeIs(type, "Static")) return true;
                    string value = TextOf(h, edit ? 32000 : 512);
                    if (edit && (!Own(h) || !PlainEdit(h, GetWindowLong(h, -16)))) { label = ""; return true; }
                    if (value.Length == (edit ? 32000 : 512)) limited = true;
                    if (!String.IsNullOrWhiteSpace(value)) text.AppendLine(value);
                    if (!edit && !button) { label = value; return true; }
                    string caption = edit ? (String.IsNullOrWhiteSpace(label) ? "文本框" : label) : value;
                    label = "";
                    if (!IsWindowEnabled(window) || !IsWindowEnabled(h) || edit && (style & 0x800) != 0 || !Tag(h)) return true;
                    string id = Guid.NewGuid().ToString("N");
                    string action = edit ? "set_text" : "invoke";
                    controls.Add(id, new Element { Handle = h, Class = type, Action = action, Caption = value, Style = style, Id = GetDlgCtrlID(h) });
                    items.Add(new Map { { "control_id", id }, { "action", action }, { "role", edit ? "text" : "button" },
                        { "name", LiveCommon.Clip(caption.Replace("&","").Trim(), 120) }, { "value", edit ? LiveCommon.Clip(value, 200) : "" } });
                    return true;
                }
                catch (Exception ex) { error = ex; return false; }
            }, IntPtr.Zero);
            if (error != null) throw error;
            Check();
            string all = LiveCommon.Clip(text.ToString(), 500000);
            if (offset < 0 || offset > all.Length || offset < all.Length && Char.IsLowSurrogate(all[offset])) throw new LiveFailure("stale");
            string part = LiveCommon.Clip(all.Substring(offset), LiveCommon.MaxText);
            int end = offset + part.Length;
            return new Map { { "site", "后台应用" }, { "title", title }, { "text", part }, { "controls", items.ToArray() },
                { "nextOffset", end < all.Length ? (int?)end : null }, { "truncated", limited || text.Length > all.Length } };
        }

        public void Act(string id, string action, string text)
        {
            Check();
            Element element;
            if (!controls.TryGetValue(id, out element) || element.Action != action) throw new LiveFailure("stale");
            LiveCommon.CheckText(text);
            controls.Clear();
            var h = element.Handle;
            if (!IsWindowEnabled(window) || !Tagged(h) || !IsChild(window, h) || !IsWindowEnabled(h) || !IsWindowVisible(h) ||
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
                if (SendMessageTimeout(h, 0xF5, IntPtr.Zero, (string)null, 0x23, 1200, out result) == IntPtr.Zero)
                    throw new LiveFailure("result");
                // A delivered button message is not proof of its application-specific effect.
                return;
            }
            if (action != "set_text" || !Edit(element.Class) || (element.Style & 0x820) != 0 ||
                !PlainEdit(h, GetWindowLong(h,-16))) throw new LiveFailure("unsupported");
            if (SendMessageTimeout(h, 12, IntPtr.Zero, text, 0x23, 1100, out result) == IntPtr.Zero || result == IntPtr.Zero ||
                !Tagged(h) || TextOf(h, 32000).Replace("\r\n","\n") != text.Replace("\r\n","\n")) throw new LiveFailure("result");
        }

        private static bool Painted(Bitmap bmp)
        {
            // Some off-screen windows return TRUE but leave the device context untouched.
            // Reject an untouched center or an apparently blank client, even with a title bar.
            var colors = new HashSet<int>();
            int unchanged = 0, count = 0;
            for (int y = Math.Min(40, bmp.Height / 5); y < bmp.Height - 5; y += Math.Max(1, bmp.Height / 160))
            for (int x = 6; x < bmp.Width - 6; x += Math.Max(1, bmp.Width / 160))
            {
                int rgb = bmp.GetPixel(x, y).ToArgb() & 0xFFFFFF;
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
                if (!GetWindowRect(window, out r)) throw new LiveFailure("window");
                int w = r.Right - r.Left, h = r.Bottom - r.Top;
                if (w < 20 || h < 20 || w > 4096 || h > 4096 || w * h > 2200000) throw new LiveFailure("pixels");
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
                    if (!ok || !GetWindowRect(window, out after) || after.Right - after.Left != w ||
                        after.Bottom - after.Top != h || !Painted(frame)) continue;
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
            Clear();
            if (Tagged(window)) RemoveProp(window, mark);
        }
    }
}
