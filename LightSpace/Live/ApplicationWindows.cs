using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal sealed partial class NativeSurface
    {
        private readonly ApplicationJob application;
        private readonly bool canvas, readOnly;
        private readonly string pageMark = "LightSpace.Page." + Guid.NewGuid().ToString("N");
        private readonly string numberMark = "LightSpace.No." + Guid.NewGuid().ToString("N");
        private readonly Dictionary<IntPtr,int> numbers = new Dictionary<IntPtr,int>();
        private int serial;
        private readonly Dictionary<string, IntPtr> pages = new Dictionary<string, IntPtr>();
        private readonly Dictionary<string,string> titles = new Dictionary<string,string>();
        private readonly Dictionary<IntPtr, IntPtr> stamps = new Dictionary<IntPtr, IntPtr>();

        internal NativeSurface(string station, ApplicationJob job, bool allowCanvas, bool locked)
        {
            desktop = station;
            application = job;
            canvas = allowCanvas;
            readOnly = locked;
            var timer = Stopwatch.StartNew();
            IntPtr previous = IntPtr.Zero;
            while (timer.ElapsedMilliseconds < 14500)
            {
                var list = TopWindows();
                var candidate = list.OrderByDescending(h => IsWindowEnabled(h)).ThenByDescending(Area).FirstOrDefault();
                if (candidate != IntPtr.Zero && candidate == previous && Tag(candidate))
                {
                    // Some frameworks publish a visible HWND before its
                    // message loop is ready. Observe only, never replay an action.
                    try { TextOf(candidate,160); }
                    catch (LiveFailure) { Thread.Sleep(100); continue; }
                    window = candidate;
                    Number(candidate);
                    return;
                }
                previous = candidate;
                Thread.Sleep(155);
            }
            throw new LiveFailure("window");
        }

        // On an invisible station IsWindowVisible also tests the invisible
        // desktop ancestor. Stop at the application's top-level window. Require
        // WS_VISIBLE at every level and never expose a hidden control.
        private bool VisibleInTask(IntPtr h)
        {
            if (application.Local) return IsWindowVisible(h);
            for (int i = 0; h != IntPtr.Zero && i < 64; i++)
            {
                int style = GetWindowLong(h, -16);
                if ((style & 0x10000000) == 0) return false;
                if ((style & 0x40000000) == 0) return i == 0 || h == window;
                h = GetAncestor(h, 1);
            }
            return false;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

        private static long Area(IntPtr h)
        {
            Rect r;
            if (!GetWindowRect(h, out r) || r.Right <= r.Left || r.Bottom <= r.Top) return 0;
            return ((long)r.Right - r.Left) * ((long)r.Bottom - r.Top);
        }

        // The Windows input indicator may be hosted inside the application PID.
        // It is neither a task document nor a dialog, even on a non-input desktop.
        internal static bool IsAuxiliaryWindow(string type)
        {
            return type == "#32768" || type == "tooltips_class32" || type == "SysShadow" ||
                type == "UAC_InputIndicatorOverlayWnd" || type == "UAC Input Indicator";
        }

        private List<IntPtr> TopWindows()
        {
            if (!Valid) throw new LiveFailure("window");
            application.VerifyDesktop();
            IntPtr desk = DesktopNative.GetThreadDesktop(DesktopNative.GetCurrentThreadId());
            if (desk == IntPtr.Zero) throw new LiveFailure("window");
            var result = new List<IntPtr>();
            EnumDesktopWindows(desk, delegate(IntPtr h, IntPtr unused)
            {
                if (!VisibleInTask(h) || IsIconic(h) || !Own(h) || Area(h) <= 1024) return true;
                string type = ClassOf(h);
                if (IsAuxiliaryWindow(type)) return true;
                if ((GetWindowLong(h, -20) & 0x80) != 0 && !IsWindowEnabled(h)) return true;
                result.Add(h);
                return result.Count < 32;
            }, IntPtr.Zero);
            return result;
        }

        private int Number(IntPtr h)
        {
            int id;
            if (numbers.TryGetValue(h,out id) && GetProp(h,numberMark)==new IntPtr(id)) return id;
            id=++serial;
            if (!Own(h) || !SetProp(h,numberMark,new IntPtr(id))) throw new LiveFailure("window_id");
            numbers[h]=id;
            return id;
        }

        private void ForgetNumbers(bool all)
        {
            foreach(var pair in numbers.ToArray())
            {
                bool valid=Own(pair.Key) && GetProp(pair.Key,numberMark)==new IntPtr(pair.Value);
                if (valid && !all) continue;
                if (valid) RemoveProp(pair.Key,numberMark);
                numbers.Remove(pair.Key);
            }
        }

        private void ClearWindows()
        {
            foreach (var item in stamps)
                if (Own(item.Key) && GetProp(item.Key, pageMark) == item.Value) RemoveProp(item.Key, pageMark);
            stamps.Clear();
            pages.Clear();
            titles.Clear();
        }

        // Re-listing invalidates every ticket. Only the worker knows HWNDs.
        // Changing the selected view never calls a focus or activation API.
        internal Map[] ListAppWindows()
        {
            ClearWindows();
            ForgetNumbers(false);
            var result = new List<Map>();
            var watch = Stopwatch.StartNew();
            foreach (var h in TopWindows())
            {
                if (watch.ElapsedMilliseconds > 3200) break;
                string title;
                try { title = TextOf(h, 160); }
                catch (LiveFailure) { continue; }
                string id = Guid.NewGuid().ToString("N");
                var stamp = new IntPtr(StampFor(id));
                if (!Own(h) || !SetProp(h, pageMark, stamp)) continue;
                uint process;
                if (DesktopNative.GetWindowThreadProcessId(h,out process)==0 || !Own(h)) continue;
                stamps[h] = stamp;
                pages.Add(id, h);
                titles.Add(id,title);
                result.Add(new Map { { "window_id", id }, { "number", Number(h) },
                    { "primary_process", process==application.PrimaryPid }, { "title", title }, { "selected", h == window && Tagged(h) },
                    { "enabled", IsWindowEnabled(h) }, { "dialog", GetWindow(h, 4) != IntPtr.Zero || ClassOf(h) == "#32770" } });
            }
            return result.ToArray();
        }

        private static int StampFor(string id)
        {
            return (BitConverter.ToInt32(Guid.ParseExact(id, "N").ToByteArray(), 0) & Int32.MaxValue) | 1;
        }

        internal void SelectAppWindow(string ticket)
        {
            Disarm();
            IntPtr selected;
            if (!pages.TryGetValue(ticket, out selected) || !TopWindows().Contains(selected) ||
                GetProp(selected, pageMark) != stamps[selected] || TextOf(selected,160)!=titles[ticket] ||
                !Own(selected) || GetProp(selected,pageMark)!=stamps[selected]) throw new LiveFailure("window_id");
            Confirm();
            if (!Own(selected) || GetProp(selected,pageMark)!=stamps[selected]) throw new LiveFailure("window_id");
            ClearWindows();
            Clear();
            if (Tagged(window)) RemoveProp(window, mark);
            tagged.Clear();
            window = IntPtr.Zero;
            if (!Tag(selected)) throw new LiveFailure("window_id");
            window = selected;
            Check();
        }
    }
}
