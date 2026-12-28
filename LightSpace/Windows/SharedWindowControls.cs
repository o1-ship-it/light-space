using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // Explicitly shared, already running applications belong to the user.
    // Never put them in a job, move their windows, activate them, send system
    // input or follow new dialogs. This adapter can address one HWND only.
    internal sealed partial class SharedWindowControls
    {
        private readonly WindowTarget target;
        private readonly WindowLease lease;
        private readonly Dictionary<string, Item> tickets = new Dictionary<string, Item>();
        private readonly Dictionary<IntPtr, string> edits = new Dictionary<IntPtr, string>();
        private readonly List<Item> choices = new List<Item>();
        private readonly Stopwatch age = new Stopwatch();
        private int generation;

        [StructLayout(LayoutKind.Sequential)]
        private struct Box { internal int Left, Top, Right, Bottom; }

        private sealed class Item
        {
            internal IntPtr Window, Parent;
            internal Box Area;
            internal string Class, Action, Original;
            internal int Style, Number;
            internal Item Label;
            internal bool? Selected;
        }

        private delegate bool Visit(IntPtr window, IntPtr unused);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr root, Visit callback, IntPtr unused);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, int which);
        [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr window);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Box area);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowLong(IntPtr window, int field);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int len);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(
            IntPtr window, int message, IntPtr w, IntPtr l, int flags, int ms, out IntPtr result);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(
            IntPtr window, int message, IntPtr w, StringBuilder l, int flags, int ms, out IntPtr result);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(
            IntPtr window, int message, IntPtr w, string l, int flags, int ms, out IntPtr result);
        [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(int access, bool inherit, int pid);
        [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(SafeProcessHandle process, int rights, out SafeFileHandle token);
        [DllImport("advapi32.dll")] private static extern bool GetTokenInformation(SafeFileHandle token, int kind, out int value, int length, out int used);

        internal SharedWindowControls(WindowTarget target, WindowLease lease)
        {
            this.target = target;
            this.lease = lease;
            VerifyAccount();
        }

        private static string ClassName(IntPtr window)
        {
            var text = new StringBuilder(256);
            if (GetClassName(window, text, text.Capacity) == 0) throw new LiveFailure("stale");
            return text.ToString();
        }

        private static bool Is(string name, string type)
        {
            return name.Equals(type, StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("WindowsForms10." + type + ".", StringComparison.OrdinalIgnoreCase);
        }

        private static bool Clear(SafeFileHandle token, int field)
        {
            int value, length;
            return GetTokenInformation(token, field, out value, 4, out length) && length == 4 && value == 0;
        }

        private void VerifyAccount()
        {
            if (!lease.IsValid || target.Pid == DesktopNative.GetCurrentProcessId()) throw new LiveFailure("scope");
            target.Validate();
            string root = ClassName(target.Handle);
            if (root == "#32770" || root == "Shell_TrayWnd" || root == "Progman" || root == "WorkerW" ||
                root == "ConsoleWindowClass" || root == "CASCADIA_HOSTING_WINDOW_CLASS" ||
                target.ProcessName.StartsWith("LightSpace.", StringComparison.OrdinalIgnoreCase) ||
                target.ProcessName.Equals("轻境", StringComparison.OrdinalIgnoreCase) ||
                target.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase) ||
                target.ProcessName.Equals("CredentialUIBroker", StringComparison.OrdinalIgnoreCase))
                throw new LiveFailure("unsupported");
            using (var process = OpenProcess(0x1000, false, target.Pid))
            {
                SafeFileHandle token;
                if (process.IsInvalid || !OpenProcessToken(process, 8, out token)) throw new LiveFailure("scope");
                using (token)
                using (var current = WindowsIdentity.GetCurrent())
                using (var owner = new WindowsIdentity(token.DangerousGetHandle()))
                {
                    if (current.User == null || !current.User.Equals(owner.User)) throw new LiveFailure("scope");
                    if (!Clear(token, 20 /* TokenElevation */)) throw new LiveFailure("elevation");
                    if (!Clear(token, 26 /* TokenUIAccess */)) throw new LiveFailure("ui_access");
                }
            }
            if (!IsWindowEnabled(target.Handle)) throw new LiveFailure("stale");
            Background();
        }

        private void Background()
        {
            IntPtr foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero)
            {
                // A private, non-input test desktop can have no foreground.
                // On the input desktop a null handle can mean focus is in transit.
                try { DesktopNative.EnsureNonInput(DesktopNative.GetThreadDesktop(DesktopNative.GetCurrentThreadId())); }
                catch { throw new InvalidOperationException("无法确认所选窗口处于后台，已让位。"); }
                return;
            }
            uint pid;
            if (DesktopNative.GetWindowThreadProcessId(foreground, out pid) == 0 || pid == target.Pid)
                throw new InvalidOperationException("所选程序正在前台或焦点正在切换，已让位。请在该程序回到后台后重新读取。");
        }

        private bool Bound(IntPtr child)
        {
            if (child == IntPtr.Zero || child == target.Handle || GetAncestor(child, 2) != target.Handle) return false;
            for (int i = 0; i < 32 && child != IntPtr.Zero; i++, child = GetAncestor(child, 1))
            {
                uint pid;
                if (DesktopNative.GetWindowThreadProcessId(child, out pid) != target.ThreadId || pid != target.Pid ||
                    !IsWindowVisible(child) || !IsWindowEnabled(child)) return false;
                if (child == target.Handle) return true;
                string name = ClassName(child);
                if (name.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    i > 0 && (Is(name, "Edit") || Is(name, "ComboBox") || name.IndexOf("RichEdit", StringComparison.OrdinalIgnoreCase) >= 0))
                    return false;
            }
            return false;
        }

        private static bool Unmasked(IntPtr window)
        {
            IntPtr result;
            return (GetWindowLong(window, -16) & 0x20) == 0 &&
                SendMessageTimeout(window, 0xd2 /* EM_GETPASSWORDCHAR */, IntPtr.Zero, IntPtr.Zero, 0x23, 250, out result) != IntPtr.Zero &&
                result == IntPtr.Zero;
        }

        private string Text(IntPtr h, bool edit)
        {
            IntPtr result;
            if (!Bound(h) || edit && !Unmasked(h)) throw new LiveFailure("stale");
            var value = new StringBuilder(edit ? 32002 : 1026);
            if (SendMessageTimeout(h, 13, new IntPtr(value.Capacity), value, 0x23, 250, out result) == IntPtr.Zero)
                throw new LiveFailure("timeout");
            if (!Bound(h) || edit && !Unmasked(h)) throw new LiveFailure("stale");
            return value.ToString();
        }

        private void Current(int expected)
        {
            if (lease.ControlCheckpoint() != expected || !lease.IsValid) throw new LiveFailure("stale");
            Background();
        }

        internal Map Inspect(int offset)
        {
            tickets.Clear();
            edits.Clear();
            choices.Clear();
            age.Reset();
            VerifyAccount();
            generation = lease.ControlCheckpoint();
            Box root;
            if (!GetWindowRect(target.Handle, out root)) throw new LiveFailure("stale");
            var controls = new List<Map>();
            var labels = new List<Item>();
            var candidates = new List<Item>();
            var regions = new List<Map>();
            var text = new StringBuilder();
            var limit = Stopwatch.StartNew();
            int visited = 0;
            bool limited = false;
            Exception error = null;
            EnumChildWindows(target.Handle, delegate(IntPtr h, IntPtr unused)
            {
                try
                {
                    if (++visited > 512 || candidates.Count >= LiveCommon.MaxControls || text.Length > 460000 ||
                        limit.ElapsedMilliseconds > 2200) { limited = true; return false; }
                    if (!Bound(h)) return true;
                    string name = ClassName(h);
                    int style = GetWindowLong(h, -16);
                    bool edit = Is(name, "Edit");
                    bool button = Is(name, "Button") && ((style & 15) <= 1 || (style & 15) == 11);
                    if (!edit && !button && !Is(name, "Static") || edit && !Unmasked(h)) return true;
                    Background();
                    string value = Text(h, edit);
                    if (!String.IsNullOrWhiteSpace(value)) text.AppendLine(value);
                    if (value.Length > (edit ? 32000 : 1024)) { limited = true; return true; }
                    if (edit) edits.Add(h, value);
                    if (edit && (style & 0x800) != 0) return true;
                    Box box;
                    if (!GetWindowRect(h, out box) || box.Left < root.Left || box.Top < root.Top ||
                        box.Right > root.Right || box.Bottom > root.Bottom || box.Left >= box.Right || box.Top >= box.Bottom)
                        return true;
                    var item = new Item { Window = h, Parent = GetAncestor(h, 1), Area = box, Class = name,
                        Action = edit ? "set_text" : "invoke", Original = value, Style = style, Number = GetDlgCtrlID(h) };
                    if (!edit && !button)
                    {
                        if (!String.IsNullOrWhiteSpace(value) && value.Length <= 120) labels.Add(item);
                        return true;
                    }
                    if (button && String.IsNullOrWhiteSpace(value))
                    {
                        if ((style & 15) != 11 || !name.StartsWith("WindowsForms10.", StringComparison.OrdinalIgnoreCase)) return true;
                        item.Selected = Selection(item);
                        if (!item.Selected.HasValue) return true;
                        choices.Add(item);
                    }
                    candidates.Add(item);
                    return true;
                }
                catch (Exception e) { error = e; return false; }
            }, IntPtr.Zero);
            if (error != null) throw error;
            target.Validate();
            Current(generation);
            // An incomplete inspection must not authorize an action on a form
            // whose remaining values were not seen.
            if (limited) candidates.Clear();
            foreach (var item in candidates)
            {
                bool edit = item.Action == "set_text", radio = item.Selected.HasValue;
                if (edit || radio) item.Label = SideLabel(item, labels, radio);
                if (radio && item.Label == null) continue;
                string name = item.Label != null ? (radio ? "右侧标签 · " : "左侧标签 · ") + item.Label.Original :
                    edit ? "文本框" : LiveCommon.Clip(item.Original, 120);
                string id = Guid.NewGuid().ToString("N");
                tickets.Add(id, item);
                Box box = item.Area;
                regions.Add(new Map { { "index", controls.Count }, { "x", box.Left - root.Left }, { "y", box.Top - root.Top },
                    { "width", box.Right - box.Left }, { "height", box.Bottom - box.Top } });
                controls.Add(new Map { { "control_id", id }, { "action", item.Action }, { "role", edit ? "text" : radio ? "option" : "button" },
                    { "name", name }, { "value", edit ? LiveCommon.Clip(item.Original, 200) : radio ? (item.Selected.Value ? "已选中" : "未选中") : "" } });
            }
            string all = text.ToString();
            if (offset < 0 || offset > all.Length || offset < all.Length && Char.IsLowSurrogate(all[offset])) throw new LiveFailure("stale");
            string part = LiveCommon.Clip(all.Substring(offset), LiveCommon.MaxText);
            int end = offset + part.Length;
            var response = new Map { { "site", "本人共享的现有窗口" }, { "title", "已授权窗口" }, { "text", part },
                { "controls", controls.ToArray() }, { "nextOffset", end < all.Length ? (int?)end : null }, { "truncated", limited } };
            if (regions.Count > 0)
                response["layout"] = new Map { { "width", root.Right - root.Left }, { "height", root.Bottom - root.Top },
                    { "regions", regions.ToArray() } };
            age.Restart();
            return response;
        }

        private bool Same(Item item)
        {
            Box area;
            IntPtr h = item.Window;
            return Bound(h) && GetAncestor(h, 1) == item.Parent && GetDlgCtrlID(h) == item.Number &&
                GetWindowLong(h, -16) == item.Style && ClassName(h) == item.Class &&
                GetWindowRect(h, out area) && area.Equals(item.Area);
        }

        internal void Act(string id, string action, string value, Func<bool> confirm)
        {
            Item item = null;
            if (id != null) tickets.TryGetValue(id, out item);
            tickets.Clear();
            if (item == null || item.Action != action || !age.IsRunning || age.ElapsedMilliseconds >= 60000)
                throw new LiveFailure("stale");
            LiveCommon.CheckText(value);
            bool edit = action == "set_text";
            if (!edit && (action != "invoke" || value.Length != 0)) throw new LiveFailure("unsupported");
            if (confirm == null || !confirm()) throw new LiveFailure("expired");
            VerifyAccount();
            Current(generation);
            // A valid button can now submit a different user's edit. Never
            // dispatch it against changed contents, even if the HWND survived.
            if (!edit)
            {
                var limit = Stopwatch.StartNew();
                foreach (var option in choices)
                {
                    Background();
                    if (limit.ElapsedMilliseconds > 1800 || !Same(option) || Selection(option) != option.Selected)
                        throw new LiveFailure("stale");
                }
                foreach (var pair in edits)
                {
                    Background();
                    if (limit.ElapsedMilliseconds > 1800 || !Is(ClassName(pair.Key), "Edit") ||
                        Text(pair.Key, true) != pair.Value) throw new LiveFailure("stale");
                }
            }
            if (item.Label != null && (!Same(item.Label) || Text(item.Label.Window, false) != item.Label.Original))
                throw new LiveFailure("stale");
            if (!Same(item) || Text(item.Window, edit) != item.Original) throw new LiveFailure("stale");
            target.Validate();
            if (!Same(item) || edit && !Unmasked(item.Window)) throw new LiveFailure("stale");
            Current(generation);
            if (age.ElapsedMilliseconds >= 60000 || !confirm()) throw new LiveFailure("expired");
            Background();
            IntPtr result;
            if (edit)
            {
                if (SendMessageTimeout(item.Window, 12 /* WM_SETTEXT */, IntPtr.Zero, value, 0x23, 800, out result) == IntPtr.Zero ||
                    result == IntPtr.Zero) throw new LiveFailure("result");
                if (!confirm()) throw new LiveFailure("partial");
                try
                {
                    Current(generation);
                    if (!Same(item) || Text(item.Window, true).Replace("\r\n", "\n") != value.Replace("\r\n", "\n"))
                        throw new LiveFailure("result");
                }
                catch { throw new LiveFailure("result"); }
                return;
            }
            if (item.Selected.HasValue)
            {
                if (Selection(item, confirm) != item.Selected) throw new LiveFailure("stale");
                return;
            }
            // A button notification targets its verified parent. BM_CLICK would
            // synthesize a down/up pair and can set focus on the user's desktop.
            // Do not infer the application outcome from message delivery.
            if (SendMessageTimeout(item.Parent, 0x111 /* WM_COMMAND / BN_CLICKED */, new IntPtr(item.Number & 0xffff),
                    item.Window, 0x23, 800, out result) == IntPtr.Zero) throw new LiveFailure("result");
        }
    }
}

