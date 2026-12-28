using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LightSpace
{
    internal static partial class UITests
    {
        // Invoked only from PrivateDesktop after it verifies this process is
        // bound to its non-input test desktop. No SendKeys or physical input.
        private static async Task Lab()
        {
            manager.ClientSize = scale == 100 ? Ui.Size(1036, 688) : Ui.Size(788, 466);
            await Snapshot("lab-home");
            Require(Field<ActionButton>("实验室 · 代码与报告").Enabled, "Missing lab launch");
            Options choices;
            using (var dialog = new LabDialog())
            {
                dialog.Show(manager);
                var controls = Children(dialog).OfType<ActionButton>().ToArray();
                controls.Single(b => b.Text == "用模拟 CSV").PerformClick();
                await Snapshot("lab-picker", dialog);
                controls.Single(b => b.Text == "启动实验室").PerformClick();
                choices = dialog.Choices;
                Require(choices != null && choices.UseAgent && choices.Engine == "python" &&
                    choices.MaterialFormat == "csv", "Wrong independent lab defaults");
                dialog.Close();
            }
            await manager.BeginTask(choices);
            var t = owner.State().Space;
            Require(t != null && t.Lab != null && t.IsAgent && t.Valid, "Real independent lab failed to start");
            Act("运行");
            await Until(() => t.Lab.Latest != null && !owner.State().Busy, "Run default example");
            Require(t.Lab.Latest.Output.Contains("13.0 ms"), "Wrong example result");
            await Snapshot("lab-python");
            Act("实验材料");
            await Snapshot("lab-material");
            Act("写报告");
            Act("示例报告");
            Act("追加输出");
            await Snapshot("lab-draft");
            Act("生成并核对");
            await Until(() => t.Lab.Reports.Length == 1 && !owner.State().Busy, "Generate sample DOCX");
            Require(t.Lab.Reports[0].Preview.Contains("13.0 ms"), "Missing run output");
            await Snapshot("lab-output");
            using (var client = new Client())
            {
                var request = client.Tool("request_access", new { mode = "lab", require_agent = true,
                    purpose = "测试独立账户运行和实验报告", duration_minutes = 3, permissions = new[] { "read", "execute", "write" } });
                manager.Navigate(1);
                manager.Sync();
                await Snapshot("lab-approval");
                Require(request["code"].Equals(owner.State().Code), "Wrong lab approval code");
                Act("批准授权");
                Require(owner.State().Rights == (Rights.Read | Rights.Write | Rights.Execute), "Wrong lab rights");
                var submitted = client.Tool("submit_program", new { workspace_id = t.Id, language = "python",
                    code = "n = int(input())\nprint('结果', n * 7)", stdin = "6\n" });
                manager.Navigate(0);
                manager.Sync();
                Act("审核程序 (1)");
                Require(!Field<ActionButton>("批准一次").Enabled && !t.Lab.Latest.Assistant, "Unreviewed code started");
                await Snapshot("lab-review");
                Field<CheckBox>("我已核对本次代码和输入").Checked = true;
                Act("批准一次");
                await Until(() => t.Lab.Latest.Assistant && !owner.State().Busy, "Approved run failed");
                var result = client.Tool("get_run_result", new { workspace_id = t.Id, run_id = submitted["run_id"] });
                Require(((string)result["stdout"]).Contains("结果 42"), "Wrong assistant result");
                client.Tool("revoke_permission", new { workspace_id = t.Id, permission = "all" });
                await Snapshot("lab-reviewed");
            }
            Act("运行代码");
            var oldRun = t.Lab.Latest;
            Act("整理 Ping");
            var stdin = Children(manager.Work.Lab).OfType<TextBox>().Single(c => c.AccessibleName == "标准输入");
            stdin.Text = LabView.ExampleRecords;
            Act("运行");
            await Until(() => t.Lab.Latest != oldRun && !owner.State().Busy, "Network example");
            Require(t.Lab.Latest.Output.Contains("IOS | 5 | 4 | 20.0%"), "Invalid network example");
            await Snapshot("lab-network");
            await Stop();
            if (scale == 100)
            {
                await manager.BeginTask(new Options { Kind = SpaceKind.Lab, UseAgent = true, Engine = "documents" });
                Require(owner.State().Space != null && owner.State().Space.Lab != null, "Document-only launch failed");
                await Snapshot("lab-documents");
                Require(!Children(manager).OfType<ActionButton>().Any(b => b.Visible && b.Text == "运行代码"), "Document task displays execution");
                await Stop();
            }
            log.WriteLine("PASS: private Lab UI, document preview, independent MCP approval and verified result");
        }
    }
}
