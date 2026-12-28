using System;
using System.Collections.Generic;
using System.Threading;
using System.Runtime.InteropServices;
using Accessibility;
using System.Windows.Forms;

namespace LightSpace
{
    internal sealed partial class SharedWindowControls
    {
        // A nearby caption is a spatial hint only. It is not the control's
        // accessible name. Never use another container or resolve a tie by order.
        private static Item SideLabel(Item item, List<Item> labels, bool right)
        {
            Item only = null;
            Box box = item.Area;
            foreach (Item label in labels)
            {
                if (label.Parent != item.Parent) continue;
                Box area = label.Area;
                int gap = right ? area.Left - box.Right : box.Left - area.Right;
                int overlap = Math.Min(area.Bottom, box.Bottom) - Math.Max(area.Top, box.Top);
                int height = Math.Min(area.Bottom - area.Top, box.Bottom - box.Top);
                if (gap < 0 || gap > 12 * height || 2 * overlap < height) continue;
                if (only != null) return null;
                only = label;
            }
            return only;
        }

        [DllImport("oleacc.dll")]
        private static extern int AccessibleObjectFromWindow(IntPtr window, uint objectId, ref Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out IAccessible control);
        [DllImport("oleacc.dll")]
        private static extern int WindowFromAccessibleObject(IAccessible control, out IntPtr window);

        // Owner-drawn WinForms buttons share a class and style. Restrict
        // anonymous actions to actual radio buttons identified by the child
        // provider. Never infer the role by size or look up other windows.
        private static bool? Checked(IAccessible control, IntPtr expected)
        {
            IntPtr actual;
            if (control == null || WindowFromAccessibleObject(control, out actual) != 0 || actual != expected ||
                !Equals(control.get_accRole(0), (int)AccessibleRole.RadioButton) || control.accChildCount != 0) return null;
            object raw = control.get_accState(0);
            const AccessibleStates rejected = AccessibleStates.Unavailable | AccessibleStates.Invisible |
                AccessibleStates.Offscreen | AccessibleStates.Protected | AccessibleStates.Mixed;
            if (!(raw is int) || ((int)raw & (int)rejected) != 0) return null;
            return ((int)raw & (int)AccessibleStates.Checked) != 0;
        }

        private static int querying;
        private bool? Selection(Item item, Func<bool> confirm = null)
        {
            if (Interlocked.CompareExchange(ref querying, 1, 0) != 0) throw new LiveFailure("timeout");
            bool? state = null;
            Exception error = null;
            int dispatch = 0;
            var query = new Thread(delegate()
            {
                try
                {
                    Guid iid = typeof(IAccessible).GUID;
                    IAccessible control;
                    if (Volatile.Read(ref dispatch) != 0 || !Same(item) ||
                        AccessibleObjectFromWindow(item.Window, 0xfffffffc, ref iid, out control) != 0) return;
                    if (Volatile.Read(ref dispatch) != 0 || !Same(item)) return;
                    state = Checked(control, item.Window);
                    if (Volatile.Read(ref dispatch) != 0 || confirm == null || !state.HasValue || state != item.Selected || state.Value) return;
                    if (!Same(item.Label) || Text(item.Label.Window, false) != item.Label.Original ||
                        Text(item.Window, false) != item.Original || !Same(item)) throw new LiveFailure("stale");
                    target.Validate();
                    Current(generation);
                    if (age.ElapsedMilliseconds >= 60000 || !confirm()) throw new LiveFailure("expired");
                    Background();
                    if (Interlocked.CompareExchange(ref dispatch, 1, 0) != 0) return;
                    control.accDoDefaultAction(0);
                    if (!confirm()) throw new LiveFailure("partial");
                    if (Checked(control, item.Window) != true) throw new LiveFailure("result");
                }
                catch (LiveFailure failure) { error = failure; }
                catch (Exception) { error = new LiveFailure(dispatch == 1 ? "result" : "stale"); }
                finally { Interlocked.Exchange(ref querying, 0); }
            }) { IsBackground = true };
            try { query.Start(); }
            catch { Interlocked.Exchange(ref querying, 0); throw; }
            // One provider call in flight at most. Cancel pre-dispatch waits
            // so an unresponsive application cannot execute a late request.
            if (!query.Join(800)) throw new LiveFailure(Interlocked.CompareExchange(ref dispatch, 2, 0) == 1 ? "result" : "timeout");
            if (error != null) throw error;
            return state;
        }
    }
}
