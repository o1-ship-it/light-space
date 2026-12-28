using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LightSpace
{
    // UI-only contract. These synthetic readiness values cannot start an agent or provision an account.
    internal static class IdentityUITests
    {
        private static IEnumerable<Control> Children(Control parent)
        {
            foreach (Control item in parent.Controls)
            {
                yield return item;
                foreach (Control nested in Children(item)) yield return nested;
            }
        }

        private static void Check(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException(reason);
        }

        internal static async Task Check(ManagerForm manager, string key, Func<string, Form, Task> snapshot, TextWriter output)
        {
            DesktopNative.VerifyDesktop(PrivateDesktop.Name(key));
            Check(manager.Controller.State().Space == null, "Expected idle test manager");
            // Do not show the window picker here. Without a Show event it never enumerates windows.
            using (var window = new TaskDialog(SpaceKind.Window, null, () => true, true))
                {
                var controls=Children(window).OfType<CheckBox>().ToArray();
                Check(controls.Length==1 && !controls[0].Checked && controls[0].Text.StartsWith("允许申请读取和操作控件") &&
                    !window.Choices.UseAgent && !window.Choices.AllowWindowControls, "Unexpected account switch or implicit window control");
            }

            foreach (var kind in new[] { SpaceKind.Note, SpaceKind.Files, SpaceKind.Reader })
            {
                bool ready = false;
                int checks = 0;
                using (var bound = new TaskDialog(kind, null, () => ready, true))
                {
                    bound.Show(manager);
                    var fields = Children(bound).ToArray();
                    var use = fields.OfType<CheckBox>().Single(c => c.Text.Contains("LightSpaceAgent"));
                    var apply = fields.OfType<ActionButton>().Single(b => b.Text == "启动任务");
                    Check(use.Checked && !apply.Enabled, "Stale binding silently chose the current account");
                    ready = true;
                    fields.OfType<ActionButton>().Single(b => b.Text == "重新检查").PerformClick();
                    Check(use.Checked && apply.Enabled, "Configured account not selected after recheck");
                    use.Checked = false;
                    apply.PerformClick();
                    Check(bound.DialogResult == DialogResult.OK && !bound.Choices.UseAgent,
                        "Explicit current-account choice ignored");
                    bound.Close();
                }
                ready = false;
                using (var form = new TaskDialog(kind, null, delegate { checks++; return ready; }))
                {
                    form.Show(manager);
                    var fields = Children(form).ToArray();
                    var use = fields.OfType<CheckBox>().Single(c => c.Text.Contains("LightSpaceAgent"));
                    var apply = fields.OfType<ActionButton>().Single(b => b.Text == "启动任务");
                    var recheck = fields.OfType<ActionButton>().Single(b => b.Text == "重新检查");
                    var account = fields.OfType<Label>().Single(c => c.AccessibleName == "执行账户状态");
                    Check(!use.Checked && apply.Enabled && checks == 0 && account.Text.Contains("当前账户"),
                        "Current account must work without querying an agent");
                    var proxy = fields.OfType<CheckBox>().SingleOrDefault(c => c.Text.Contains("代理"));
                    if (kind == SpaceKind.Reader)
                    {
                        Check(proxy != null && proxy.Enabled && fields.OfType<Label>().Any(c => c.Text.Contains("Edge")),
                            "Missing current-account reader description or proxy control");
                        proxy.Checked = true;
                    }
                    form.RetryWithAgent();
                    Check(!apply.Enabled && use.Checked && recheck.Visible && account.Text.Contains("轻境账户.exe"), "Unavailable agent accepted");
                    if (proxy != null) Check(proxy.Enabled && !proxy.Checked && proxy.Text.Contains("仅本次") &&
                        fields.OfType<Label>().Any(c => c.Text.Contains("内置阅读器")) &&
                        !fields.OfType<Label>().Any(c => c.Text.Contains("Edge")), "Wrong agent reader mode or proxy");
                    if (kind == SpaceKind.Note) await snapshot("12-account-missing", form);
                    use.Checked = false;
                    Check(apply.Enabled && (proxy == null || proxy.Enabled && proxy.Checked), "Local option not restored");
                    ready = true;
                    use.Checked = true;
                    Check(apply.Enabled && use.Checked && account.Text.Contains("核验"), "Ready option not enabled");
                    await snapshot("13-account-proposal-" + kind, form);
                    ready = false;
                    apply.PerformClick(); // invokes the local form handler, never a keyboard or mouse event
                    Check(form.DialogResult != DialogResult.OK && !apply.Enabled && use.Checked,
                        "Agent disappeared while the form was open");
                    ready = true;
                    recheck.PerformClick();
                    Check(apply.Enabled && use.Checked && !recheck.Visible, "Manual readiness retry failed");
                    apply.PerformClick();
                    Check(form.DialogResult == DialogResult.OK && form.Choices.UseAgent && !form.Choices.UseLocalProxy &&
                        !form.Choices.ShareLocalProxy &&
                        form.Choices.Minutes == 15 && form.Choices.Kind == kind, "Incorrect agent options");
                    form.Close();
                }
            }
            using (var sheet = new TaskDialog(SpaceKind.Reader, null, () => true, true))
            {
                sheet.Show(manager);
                var controls = Children(sheet).ToArray();
                var share = controls.OfType<CheckBox>().Single(c => c.Text.Contains("代理"));
                var identity = controls.OfType<CheckBox>().Single(c => c.Text.Contains("LightSpaceAgent"));
                Check(!share.Checked && identity.Checked, "Route must be opt-in");
                share.Checked = true;
                identity.Checked = false;
                Check(!share.Checked, "Agent proxy choice carried to user");
                identity.Checked = true;
                Check(!share.Checked, "Agent proxy choice survived a changed identity");
                share.Checked = true;
                controls.OfType<TextBox>().Single(t => t.AccessibleName == "公开 HTTPS 文章地址").Text = "https://fixture.invalid/";
                controls.OfType<ActionButton>().Single(b => b.Text == "启动任务").PerformClick();
                Check(sheet.DialogResult == DialogResult.OK && sheet.Choices.UseAgent && sheet.Choices.ShareLocalProxy &&
                    !sheet.Choices.UseLocalProxy, "Independent task did not preserve explicit route selection");
                sheet.Close();
            }
            Check(manager.Controller.State().Space == null, "Option test started a task");
            output.WriteLine("PASS: synthetic account selector, stale binding, explicit opt-out, lost metadata, reader mode and proxy, no launch");
        }
    }
}
