using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LightSpace
{
    // No preview loop, global hotkey or programmatic focus changes here.
    internal sealed class LabView : Panel
    {
        private readonly ManagerForm host;
        private readonly Font mono;
        private readonly ActionButton[] tabs = new ActionButton[5];
        private readonly Panel[] pages = new Panel[5];
        private readonly TextBox source, input, result, material, heading, body, preview, proposed, proposedInput;
        private readonly Label codeLabel, inLabel, outLabel, status, materialLabel, draftHint, previewHint,
            reviewLabel, reviewInputLabel, reviewNotice;
        private readonly ActionButton open, sample, network, saveSource, run, cancel, saveOutput, saveMaterial, pasteMaterial, pasteOutput,
            make, example, clearDraft, export, remove, accept, reject;
        private readonly ComboBox format, reports;
        private readonly CheckBox checkedCode;
        private Workspace current;
        private LabProgram reviewing;
        private LabResult last;
        private LabReport[] observed;
        private int page;
        private bool local, resultVisible, changedCode, changedDraft;

        internal LabView(ManagerForm form)
        {
            host = form;
            DoubleBuffered = true;
            BackColor = Color.White;
            mono = new Font("Consolas", Ui.U(15), FontStyle.Regular, GraphicsUnit.Pixel);
            string[] labels = { "运行代码", "实验材料", "写报告", "待保存", "审核程序" };
            for (int i = 0; i < labels.Length; i++)
            {
                int index = i;
                tabs[i] = Ui.Button(this, labels[i], delegate { ShowPage(index); }, Tone.Quiet);
                pages[i] = this.Add(new Panel { Visible = false, BackColor = Color.White });
            }

            var p = pages[0];
            codeLabel = Ui.TextLabel(p, "", 14, true);
            inLabel = Ui.TextLabel(p, "标准输入", 13, true);
            outLabel = Ui.TextLabel(p, "运行结果", 14, true);
            status = Ui.TextLabel(p, "", 13, false, Ui.Muted);
            source = Box(p, "源代码", true, true);
            source.MaxLength = LabSpec.Source;
            input = Box(p, "标准输入", true, false);
            input.MaxLength = LabSpec.Input;
            source.TextChanged += delegate { changedCode = true; };
            input.TextChanged += delegate { changedCode = true; };
            result = Box(p, "运行结果", false, false);
            open = Ui.Button(p, "导入源码", OpenSource, Tone.Normal, Glyph.Folder);
            sample = Ui.Button(p, "示例", delegate { if (MayReplace(false)) LoadExample(); }, Tone.Quiet);
            network = Ui.Button(p, "整理 Ping", NetworkExample, Tone.Quiet);
            saveSource = Ui.Button(p, "另存源码", SaveSource);
            saveSource.AccessibleName = "另存源码";
            run = Ui.Button(p, "运行", delegate { Start(false); }, Tone.Accent, Glyph.Play);
            cancel = Ui.Button(p, "取消运行", delegate { host.Controller.CancelProgram(current); }, Tone.Danger);
            saveOutput = Ui.Button(p, "另存输出", delegate { if (last != null) host.SaveText("运行结果", last.Summary + "\r\n" + Lines(last.Display)); }, Tone.Normal);

            p = pages[1];
            materialLabel = Ui.TextLabel(p, "", 14, true);
            material = Box(p, "提取的正文", false, false);
            saveMaterial = Ui.Button(p, "另存正文", delegate { host.SaveText("实验材料", current.Lab.Material); }, Tone.Normal, Glyph.Save);
            pasteMaterial = Ui.Button(p, "追加到报告", delegate { Append("实验材料", current.Lab.Material); }, Tone.Accent, Glyph.Plus);

            p = pages[2];
            heading = Ui.Input(p);
            heading.MaxLength = 72;
            heading.AccessibleName = "报告标题";
            format = Ui.Combo(p, "Word   ·   DOCX", "Excel   ·   XLSX", "PowerPoint   ·   PPTX", "PDF");
            format.AccessibleName = "报告格式";
            body = Box(p, "报告正文", true, false);
            body.MaxLength = LabSpec.Report;
            heading.TextChanged += delegate { changedDraft = true; };
            body.TextChanged += delegate { changedDraft = true; };
            draftHint = Ui.TextLabel(p, "标题在上方。正文用 # 加空格分节，连续多行用 | 分列。", 13, false, Ui.Muted);
            pasteOutput = Ui.Button(p, "追加输出", delegate { if (last != null) Append("运行结果", last.Display); });
            make = Ui.Button(p, "生成并核对", CreateReport, Tone.Accent, Glyph.Check);
            example = Ui.Button(p, "示例报告", delegate { if (MayReplace(true)) ReportExample(); }, Tone.Quiet);
            clearDraft = Ui.Button(p, "清空", delegate { if (MayReplace(true)) { heading.Text = body.Text = ""; changedDraft = false; } }, Tone.Quiet);

            p = pages[3];
            reports = Ui.Combo(p);
            reports.AccessibleName = "待保存报告";
            previewHint = Ui.TextLabel(p, "", 13, false, Ui.Muted);
            preview = Box(p, "报告回读正文", false, false);
            export = Ui.Button(p, "另存报告", Export, Tone.Accent, Glyph.Save);
            remove = Ui.Button(p, "移除这份", Remove, Tone.Normal);
            reports.SelectedIndexChanged += delegate { Preview(); };

            p = pages[4];
            reviewLabel = Ui.TextLabel(p, "", 14, true);
            reviewInputLabel = Ui.TextLabel(p, "本次标准输入", 14, true);
            proposed = Box(p, "助手提交的源代码", false, true);
            proposedInput = Box(p, "助手提交的输入", false, false);
            reviewNotice = Ui.TextLabel(p, "程序可读取材料正文和可访问的公共文件，也可能联网。请逐行核对。", 13, false, Ui.Amber);
            checkedCode = Ui.Check(p, "我已核对本次代码和输入");
            checkedCode.CheckedChanged += delegate { accept.Enabled = reviewing != null && checkedCode.Checked && !local; };
            reject = Ui.Button(p, "拒绝", Reject, Tone.Normal);
            accept = Ui.Button(p, "批准一次", delegate { Start(true); }, Tone.Accent, Glyph.Play);
            Resize += delegate { Arrange(); };
        }

        private TextBox Box(Panel parent, string name, bool editable, bool code)
        {
            var box = Ui.Input(parent, true, !editable);
            box.AccessibleName = name;
            box.ShortcutsEnabled = true;
            if (code)
            {
                box.Font = mono;
                box.WordWrap = false;
                box.ScrollBars = ScrollBars.Both;
                box.AcceptsTab = editable;
            }
            return box;
        }

        private static string Lines(string text)
        {
            return text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
        }

        internal void Bind(Workspace target)
        {
            current = target;
            last = null;
            resultVisible = false;
            reviewing = null;
            observed = null;
            local = false;
            checkedCode.Checked = false;
            reviewLabel.Text = "";
            make.Text = "生成并核对";
            outLabel.Text = "运行结果";
            reports.Items.Clear();
            foreach (var field in new[] { source, input, result, material, heading, body, preview, proposed, proposedInput })
            {
                field.Clear();
                field.ClearUndo();
            }
            Visible = target != null;
            if (target == null) return;
            bool code = target.Engine != "documents";
            tabs[0].Visible = tabs[4].Visible = code;
            network.Visible = target.Engine == "python";
            if (code)
            {
                codeLabel.Text = LabSpec.SourceName(target.Engine);
                run.Text = target.Engine == "python" ? "运行" : "编译运行";
                LoadExample();
            }
            result.Text = "运行后在这里查看标准输出、错误信息和用时。";
            status.Text = "尚未运行";
            status.ForeColor = Ui.Muted;
            materialLabel.Text = target.Scope + (code && target.Lab.Material.Length > 0 ? "    ·    程序内可读 material.txt" : "");
            material.Text = target.Lab.Material.Length == 0 ? "本次没有导入材料。若要导入文件，请新建实验室任务。" : Lines(target.Lab.Material);
            format.SelectedIndex = 0;
            if (target.Lab.Material.Length == 0) ReportExample();
            else
            {
                heading.Text = "实验记录";
                body.Text = "# 实验材料\r\n" + (material.Text.Length < LabSpec.Report - 32 ? material.Text : "请从「实验材料」复制需要的内容。");
            }
            changedCode = changedDraft = false;
            ShowPage(code ? 0 : target.Lab.Material.Length == 0 ? 2 : 1);
            Arrange();
            Sync(host.Controller.State());
        }

        internal void ShowReview() { if (current!=null && current.Lab.Pending!=null) ShowPage(4); }

        private void ShowPage(int index)
        {
            if (current == null) return;
            page = index;
            for (int i = 0; i < 5; i++)
            {
                pages[i].Visible = i == index;
                tabs[i].Style = i == index ? Tone.Tint : i == 4 && reviewing != null ? Tone.Accent : Tone.Quiet;
                tabs[i].Invalidate();
            }
        }

        private void Arrange()
        {
            if (current == null) return;
            int w = Ui.L(Width), h = Ui.L(Height) - 44;
            bool code = current.Engine != "documents";
            int n = code ? 5 : 3, gap = 6, cell = Math.Min(134, (w - gap * (n - 1)) / n), x = 0;
            for (int i = 0; i < 5; i++)
            {
                if (code || i != 0 && i != 4)
                {
                    tabs[i].Place(x, 0, cell, 35);
                    x += cell + gap;
                }
                pages[i].Place(0, 44, w, h);
            }
            int left = (w - 16) / 2, mid = left + 16, right = w - mid;
            int bottom = h - 37, stdin = Math.Min(80, Math.Max(44, h / 6));
            codeLabel.Place(0, 0, left - (current.Engine == "python" ? 153 : 64), 26);
            network.Place(left - 146, 0, 91, 26);
            sample.Place(left - 54, 0, 54, 26);
            source.Place(0, 31, left, bottom - 72 - stdin);
            inLabel.Place(0, bottom - 36 - stdin, left, 24);
            input.Place(0, bottom - 9 - stdin, left, stdin);
            outLabel.Place(mid, 0, right, 26);
            result.Place(mid, 31, right, bottom - 40);
            bool narrow = left < 325;
            open.Text = narrow ? "导入" : "导入源码";
            open.Place(0, bottom, narrow ? 70 : 102, 36);
            saveSource.Place(narrow ? 75 : 109, bottom, narrow ? 83 : 95, 36);
            int runWidth = narrow ? 110 : 113;
            run.Place(left - runWidth, bottom, runWidth, 36);
            cancel.Place(left - runWidth, bottom, runWidth, 36);
            status.Place(mid, bottom - 2, right - 101, 40);
            saveOutput.Place(w - 97, bottom, 97, 36);

            materialLabel.Place(0, 0, w, 26);
            material.Place(0, 32, w, bottom - 41);
            saveMaterial.Place(w - 267, bottom, 120, 36);
            pasteMaterial.Place(w - 137, bottom, 137, 36);

            heading.Place(0, 0, w - 214, 31);
            format.Place(w - 202, 0, 202, 31);
            draftHint.Place(0, 34, w, 25);
            body.Place(0, 62, w, bottom - 71);
            example.Place(0, bottom, 88, 36);
            clearDraft.Place(93, bottom, 64, 36);
            pasteOutput.Place(w - 242, bottom, 100, 36);
            make.Place(w - 132, bottom, 132, 36);

            reports.Place(0, 0, w, 31);
            previewHint.Place(0, 34, w, 25);
            preview.Place(0, 62, w, bottom - 71);
            remove.Place(w - 242, bottom, 104, 36);
            export.Place(w - 128, bottom, 128, 36);

            int col = (w * 2) / 3;
            reviewLabel.Place(0, 0, col, 27);
            reviewInputLabel.Place(col + 12, 0, w - col - 12, 27);
            proposed.Place(0, 31, col, bottom - 76);
            proposedInput.Place(col + 12, 31, w - col - 12, bottom - 76);
            reviewNotice.Place(0, bottom - 41, w, 34);
            checkedCode.Place(0, bottom, w - 222, 36);
            reject.Place(w - 212, bottom, 86, 36);
            accept.Place(w - 116, bottom, 116, 36);
        }

        internal void Sync(Snapshot state)
        {
            if (current == null || state.Space != current) return;
            var lab = current.Lab;
            bool ready = !state.Busy && !local && !state.Stopping && current.Valid;
            bool running = host.Controller.RunningProgram(current);
            run.Visible = !running;
            cancel.Visible = running;
            open.Enabled = saveSource.Enabled = network.Enabled = run.Enabled = sample.Enabled = make.Enabled = ready;
            source.ReadOnly = input.ReadOnly = !ready;
            if (lab.Latest != last && lab.Latest != null)
            {
                last = lab.Latest;
                resultVisible = true;
                result.Text = Lines(last.Display);
                outLabel.Text = last.Assistant ? "助手程序的运行结果" : "本机程序的运行结果";
                status.Text = last.Summary;
                status.ForeColor = last.State == "ok" ? Ui.Deep : Ui.Red;
            }
            saveOutput.Enabled = pasteOutput.Enabled = resultVisible && last != null && ready;
            pasteMaterial.Enabled = saveMaterial.Enabled = lab.Material.Length != 0;
            var pending = lab.Pending;
            if (pending != reviewing || pending == null && reviewLabel.Text.Length == 0)
            {
                reviewing = pending;
                checkedCode.Checked = false;
                tabs[4].Text = pending == null ? "审核程序" : "审核程序 (1)";
                tabs[4].Style = page == 4 ? Tone.Tint : pending != null ? Tone.Accent : Tone.Quiet;
                tabs[4].Invalidate();
                proposed.Text = pending == null ? "" : Lines(pending.Code);
                proposedInput.Text = pending == null ? "" : Lines(pending.Stdin);
                proposed.ClearUndo();
                proposedInput.ClearUndo();
                reviewLabel.Text = pending == null ? "没有待审核的程序" :
                    LabSpec.Label(current.Engine) + "   ·   " + pending.Id.Substring(0, 8) + "   ·   " + pending.Code.Length + " 字符";
            }
            checkedCode.Enabled = reject.Enabled = pending != null && ready;
            accept.Enabled = checkedCode.Enabled && checkedCode.Checked;
            var queue = lab.Reports;
            if (queue != observed)
            {
                observed = queue;
                tabs[3].Text = queue.Length == 0 ? "待保存" : "待保存 (" + queue.Length + ")";
                reports.Items.Clear();
                reports.Items.AddRange(queue);
                if (queue.Length > 0) reports.SelectedIndex = queue.Length - 1;
                Preview();
            }
        }

        private void LoadExample()
        {
            input.Text = "10 16 13\r\n";
            string code;
            switch (current.Engine)
            {
                case "python":
                    code = "# 三次模拟延迟，单位为毫秒\ns = input().split()\nv = list(map(int, s))\n" +
                        "avg = sum(v) / len(v)\nprint('平均延迟', avg, 'ms')\nprint('最大延迟', max(v), 'ms')";
                    break;
                case "cpp":
                    code = "#include <iostream>\nint main() {\n    int a, b, c;\n    std::cin >> a >> b >> c;\n    std::cout << (a + b + c) / 3.0 << \" ms\";\n}";
                    break;
                case "c":
                    code = "#include <stdio.h>\nint main(void) {\n    int a, b, c;\n    if (scanf(\"%d%d%d\", &a, &b, &c) != 3) return 1;\n    printf(\"%.1f ms\\n\", (a+b+c) / 3.0);\n    return 0;\n}";
                    break;
                case "java":
                    code = "import java.util.Scanner;\npublic class Main {\n    public static void main(String[] args) {\n        Scanner s = new Scanner(System.in);\n        int total = s.nextInt() + s.nextInt() + s.nextInt();\n        System.out.println(total / 3.0 + \" ms\");\n    }\n}";
                    break;
                default:
                    code = "using System;\nclass Program {\n    static void Main() {\n        string[] v = Console.ReadLine().Split();\n        int sum = 0;\n        foreach (string s in v) sum += int.Parse(s);\n        Console.WriteLine(sum / 3.0 + \" ms\");\n    }\n}";
                    break;
            }
            source.Text = Lines(code);
            changedCode = false;
        }

        private bool MayReplace(bool draft)
        {
            if (!(draft ? changedDraft : changedCode)) return true;
            var selected = current;
            return MessageBox.Show(host, draft ? "用新内容替换正在编辑的报告草稿？" : "替换当前源码和标准输入？修改的内容将被清除。",
                "确认替换", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) ==
                DialogResult.OK && current == selected;
        }

        private void ReportExample()
        {
            heading.Text = "校园网延迟测量记录";
            body.Text = Lines("# 实验目的\n用三组模拟数据比较不同测点的响应时间。所有数值均为示例，无需连接设备。\n\n" +
                "# 观测值\n测点 | 最小延迟（ms） | 最大延迟（ms） | 平均延迟（ms）\n教学楼 | 10 | 16 | 13\n图书馆 | 20 | 28 | 24\n宿舍楼 | 8 | 12 | 10\n\n" +
                "# 结果分析\n图书馆的平均延迟为 24 ms，比教学楼高 11 ms。样本量有限，无法据此判断原因。");
            changedDraft = false;
        }

        internal const string ExampleRecords = "【模拟记录】\r\nPackets: Sent = 4, Received = 4, Lost = 0\r\n" +
            "Minimum = 8ms, Maximum = 12ms, Average = 10ms\r\n" +
            "Success rate is 80 percent (4/5), round-trip min/avg/max = 10/13/16 ms\r\n" +
            "5 packet(s) transmitted\r\n5 packet(s) received\r\nround-trip min/avg/max = 20/24/28 ms\r\n";

        internal static string NetworkSource()
        {
            using (var stream = typeof(LabView).Assembly.GetManifestResourceStream("LightSpace.Ping.py"))
            using (var reader = new StreamReader(stream, Wire.Utf8))
                return Lines(reader.ReadToEnd());
        }

        private void NetworkExample(object sender, EventArgs e)
        {
            if (current == null || current.Engine != "python" || !MayReplace(false)) return;
            source.Text = NetworkSource();
            bool supplied = current.Lab.Material.Length > 0;
            input.Text = supplied ? "" : ExampleRecords;
            changedCode = false;
            host.Report(supplied ? "运行将读取已有材料。也可以在标准输入粘贴 Ping 统计。" :
                "内置模拟记录。可以替换为 Packet Tracer 或 eNSP 的 Ping 统计。");
        }

        private void SaveSource(object sender, EventArgs e)
        {
            if (current == null || String.IsNullOrWhiteSpace(source.Text)) return;
            var task = current;
            string name = LabSpec.SourceName(task.Engine);
            string ext = Path.GetExtension(name).Substring(1);
            try
            {
                string text = source.Text;
                LabSpec.ValidateProgram(text, "");
                using (var picker = Saving.Dialog(name, ext))
                {
                    picker.Filter = "UTF-8 源码 (*." + ext + ")|*." + ext;
                    if (picker.ShowDialog(host) != DialogResult.OK || current != task) return;
                    Saving.WriteNew(picker.FileName, ext, Wire.Utf8.GetBytes(text));
                    host.Controller.Record("本机另存源码 · " + LabSpec.Label(task.Engine));
                    host.Report("已保存一份新源码文件，可用 VS Code 打开。");
                }
            }
            catch (Exception ex) { host.Report(ex.Message, true); }
        }

        private void OpenSource(object sender, EventArgs e)
        {
            var task = current;
            string[] extensions = LabSpec.SourceExtensions(task.Engine);
            string filter = String.Join(";", extensions.Select(ext => "*." + ext));
            using (var picker = new OpenFileDialog { Title = "导入 UTF-8 单文件源码", RestoreDirectory = true,
                CheckFileExists = true, Multiselect = false, DereferenceLinks = false,
                Filter = "源码 (" + filter + ")|" + filter })
            {
                if (picker.ShowDialog(host) != DialogResult.OK || current != task) return;
                try
                {
                    var data = AuthorizedFolder.SnapshotFile(picker.FileName, extensions, LabSpec.Source * 4);
                    string text = Lines(Wire.Utf8.GetString(data).TrimStart('\ufeff'));
                    LabSpec.ValidateProgram(text, "");
                    if (!MayReplace(false) || current != task) return;
                    source.Text = text;
                    input.Text = "";
                    changedCode = false;
                    host.Report("已载入源码，请核对后再运行。");
                }
                catch (Exception error)
                {
                    host.Report(error is FileGrantException ? error.Message : "请使用有效的 UTF-8 单文件源码，最多 32768 字符。", true);
                }
            }
        }

        private async void Start(bool assistant)
        {
            if (current == null || local || assistant && (!checkedCode.Checked || reviewing == null)) return;
            var task = current;
            try
            {
                var code = assistant ? reviewing : new LabProgram(source.Text, input.Text);
                local = true;
                checkedCode.Checked = false;
                ShowPage(0);
                resultVisible = false;
                status.Text = "处理中…";
                status.ForeColor = Ui.Muted;
                result.Text = "正在独立账户中运行…";
                host.Sync();
                var outcome = await Task.Run(() => host.Controller.RunProgram(task, code, assistant));
                if (task == current && !host.IsDisposed) host.Report(outcome.Summary, outcome.State != "ok");
            }
            catch (Exception ex)
            {
                if (task == current && !host.IsDisposed)
                {
                    resultVisible = false;
                    status.Text = "本次未完成";
                    status.ForeColor = Ui.Red;
                    result.Text = ex.Message;
                    host.Report(ex.Message, true);
                }
            }
            finally
            {
                if (current == task && !host.IsDisposed) { local = false; host.Sync(); }
            }
        }

        private void Reject(object sender, EventArgs e)
        {
            try
            {
                host.Controller.RejectProgram(current, reviewing);
                host.Report("已拒绝这次程序，未执行。");
            }
            catch (Exception ex) { host.Report(ex.Message, true); }
        }

        private void Append(string title, string text)
        {
            var next = body.Text.TrimEnd() + "\r\n\r\n# " + title + "\r\n" + Lines(text);
            if (next.Length > LabSpec.Report)
            {
                host.Report("追加后会超过 24000 字，请只复制需要的内容。", true);
                return;
            }
            body.Text = next.TrimStart();
            ShowPage(2);
        }

        private async void CreateReport(object sender, EventArgs e)
        {
            if (current == null || local || format.SelectedIndex < 0) return;
            var task = current;
            var fmt = LabSpec.Formats[format.SelectedIndex];
            string title = heading.Text.Trim(), text = body.Text;
            try
            {
                local = true;
                make.Set("正在生成…");
                host.Sync();
                await Task.Run(() => host.Controller.Local(task, t =>
                    t.Lab.Add(t.Lab.Prepare(fmt, title, text, false, CancellationToken.None)), "本机生成报告 · " + fmt.ToUpperInvariant()));
                if (task != current || host.IsDisposed) return;
                ShowPage(3);
                host.Report("已回读生成文件，请核对后另存。");
            }
            catch (Exception ex) { if (task == current && !host.IsDisposed) host.Report(ex.Message, true); }
            finally
            {
                if (current == task && !host.IsDisposed) { make.Set("生成并核对"); local = false; host.Sync(); }
            }
        }

        private void Preview()
        {
            var report = reports.SelectedItem as LabReport;
            remove.Enabled = export.Enabled = report != null;
            preview.Text = report == null ? "" : Lines(report.Preview);
            previewHint.Text = report == null ? "暂无报告。可以先进入「写报告」生成示例。" :
                "文件回读正文" + (report.Truncated ? "（已截断）" : "") + "    ·    " +
                ((report.Bytes.Length + 1023) / 1024) + " KiB    ·    请另存需要的报告，任务结束后清空";
        }

        private void Export(object sender, EventArgs e)
        {
            var report = reports.SelectedItem as LabReport;
            if (report != null) host.SaveData(host, "实验报告", report.Format, report.Bytes);
        }

        private void Remove(object sender, EventArgs e)
        {
            var report = reports.SelectedItem as LabReport;
            var task = current;
            if (report != null && task != null && MessageBox.Show(host, "从暂存区移除所选报告？未另存的文件将丢失。", "移除报告",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK && current == task)
            {
                task.Lab.Remove(report);
                host.Sync();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed && mono != null) mono.Dispose();
            base.Dispose(disposing);
        }
    }
}
