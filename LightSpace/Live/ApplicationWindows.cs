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
        // Overview and MCP see the clipped title. Keep the complete value in
        // this worker only, for the lifetime of the corresponding window list.
        private readonly Dictionary<string,string> titleBindings = new Dictionary<string,string>();
        private readonly Dictionary<IntPtr, IntPtr> stamps = new Dictionary<IntPtr, IntPtr>();

        internal NativeSurface(string station, ApplicationJob job, bool allowCanvas, bool locked)
        {
            desktop = station;
            application = job;
            canvas = allowCanvas;
            readOnly = locked;
            var timer = Stopwatch.StartNew();
            IntPtr previous = IntPtr.Zero;
            long waitingForQt=-1;
            // Large Qt applications may not publish their first window until
            // after 15 seconds. Stay inside the manager's startup deadline.
            int limit=job.Local || job.Editor!=null ? 14500 : 23500;
            while (timer.ElapsedMilliseconds < limit && application.Valid)
            {
                var list = TopWindows();
                var candidate = list.OrderByDescending(h => IsWindowEnabled(h)).ThenByDescending(Area).FirstOrDefault();
                if (candidate != IntPtr.Zero && candidate == previous && Tag(candidate))
                {
                    // Some frameworks publish a visible HWND before its
                    // message loop is ready. Observe only, never replay an action.
                    try { TextOf(candidate,160); }
                    catch (LiveFailure) { Thread.Sleep(100); continue; }
                    if (job.QtWidgets && !ManagedFrames.WidgetReady(station,candidate,job.PrimaryPid,job.WidgetMajor))
                    {
                        if (waitingForQt<0) waitingForQt=timer.ElapsedMilliseconds;
                        if (timer.ElapsedMilliseconds-waitingForQt>=5000) throw new LiveFailure("qt_connect");
                        Thread.Sleep(120);
                        continue;
                    }
                    window = candidate;
                    Number(candidate);
                    return;
                }
                previous = candidate;
                Thread.Sleep(155);
            }
            throw new LiveFailure(waitingForQt<0 ? "window" : "qt_connect");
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
            titleBindings.Clear();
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
                string id = Guid.NewGuid().ToString("N");
                var stamp = new IntPtr(StampFor(id));
                if (!Own(h) || !SetProp(h, pageMark, stamp)) continue;
                stamps[h] = stamp;
                string binding;
                try { binding = SelectionTitle(h); }
                catch (LiveFailure) { continue; }
                string title = LiveCommon.Clip(binding,160);
                uint process;
                if (DesktopNative.GetWindowThreadProcessId(h,out process)==0 || !Own(h) ||
                    GetProp(h,pageMark)!=stamp) continue;
                pages.Add(id, h);
                titleBindings.Add(id,binding);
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

        private static string SelectionTitle(IntPtr h)
        {
            // Do not accept a title that filled the entire buffer. WM_GETTEXTLENGTH
            // alone cannot distinguish two different titles of the same length.
            string value=TextOf(h,256);
            if (value.Length<256) return value;
            value=TextOf(h,32768);
            if (value.Length>=32768) throw new LiveFailure("window_id");
            return value;
        }

        // The display title is deliberately clipped. Never compare its
        // prefix to decide if an action still refers to the same document.
        private bool SameWindowTitle(string title)
        {
            if (title==null || !Tagged(window)) return false;
            try { return SelectionTitle(window)==title && Tagged(window) &&
                VisibleInTask(window) && !IsIconic(window); }
            catch (LiveFailure) { return false; }
        }

        private bool CurrentWindowTicket(string ticket,IntPtr h)
        {
            IntPtr stamp;
            string title;
            if (!stamps.TryGetValue(h,out stamp) || !titleBindings.TryGetValue(ticket,out title) ||
                !TopWindows().Contains(h) || GetProp(h,pageMark)!=stamp || !Own(h)) return false;
            try { if (SelectionTitle(h)!=title) return false; }
            catch (LiveFailure) { return false; }
            return Own(h) && GetProp(h,pageMark)==stamp && VisibleInTask(h) && !IsIconic(h);
        }

        internal void SelectAppWindow(string ticket)
        {
            Disarm();
            IntPtr selected;
            if (!pages.TryGetValue(ticket, out selected)) throw new LiveFailure("window_id");
            try
            {
                if (!CurrentWindowTicket(ticket,selected)) throw new LiveFailure("window_id");
                Confirm();
                // The selected view and its mark stay intact on rejection.
                if (!CurrentWindowTicket(ticket,selected) || !Tag(selected)) throw new LiveFailure("window_id");
                window = selected;
                Clear();
                Check();
            }
            finally { ClearWindows(); }
        }
    }
}
