using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal sealed class AccessView : Surface
    {
        private readonly ManagerForm host;
        private readonly Surface grant, demo;
        private readonly Surface proposal;
        private readonly Label purpose, details, durationLabel, limit;
        private readonly ComboBox minutes;
        private readonly Label headline, code, scope, caution, guide, demoTitle, feedback;
        private readonly ActionButton apply, revoke, connect, read, shot, mutate, inspect, instructions;
        private readonly CheckBox view, once, text, change, stop, interact;
        private readonly ToolTip hints = new ToolTip { AutoPopDelay = 15000 };
        private Workspace task;
        private string boundCode, demoCode;
        private bool granted, limited, working;
        private Rights boundRights;
        private Client assistant;
        private Answer answer;
        private bool hasRequest, singleRequired;

        internal AccessView(ManagerForm manager)
        {
            host = manager;
            grant = this.Add(new Surface { Fill = Color.White, Stroke = Ui.Border });
            demo = this.Add(new Surface { Fill = Ui.Hex(0xe4f2ef) });
            proposal = this.Add(new Surface { Fill = Ui.Hex(0xe4f2ef), Visible = false });
            purpose = Ui.TextLabel(proposal, "", 15, true, Ui.Deep);
            details = Ui.TextLabel(proposal, "", 13, false, Ui.Deep);
            durationLabel = Ui.TextLabel(proposal, "授权时长", 14, true, Ui.Deep);
            minutes = proposal.Add(new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
                Font = Ui.Face(14), AccessibleName = "授权时长", MaxDropDownItems = 6 });
            limit = Ui.TextLabel(proposal, "", 13, false, Ui.Deep);
            headline = Ui.TextLabel(grant, "", 18, true);
            code = Ui.TextLabel(grant, "", 20, true, Ui.Accent);
            code.TextAlign = ContentAlignment.MiddleRight;
            scope = Ui.TextLabel(grant, "", 13, false, Ui.Muted);
            caution = Ui.TextLabel(grant, "", 13, false, Ui.Amber);
            guide = Ui.TextLabel(grant, "", 14, false, Ui.Muted);
            instructions = Ui.Button(grant, "查看接入说明", delegate { host.OpenHelp(); }, Tone.Normal, Glyph.Help);
            view = Ui.Check(grant, "获取画面");
            once = Ui.Check(grant, "仅限一张", true);
            text = Ui.Check(grant, "读取文本");
            change = Ui.Check(grant, "更新便笺");
            interact = Ui.Check(grant, "填写和调用控件");
            hints.SetToolTip(interact, "允许助手填写内容、调用按钮和链接，可能提交真实数据。撤销读取时会同时撤销操作。");
            text.CheckedChanged += delegate
            {
                if (!text.Checked) interact.Checked = false;
            };
            stop = Ui.Check(grant, "结束任务");
            hints.SetToolTip(once, "勾选后，本次授权只交付一张成功的截图。");
            hints.SetToolTip(stop, "允许助手结束任务。未另存内容将被清空。");
            hints.SetToolTip(view, "画面可能包含文字，画面授权本身就能看见这些信息。");
            view.CheckedChanged += delegate { once.Enabled = view.Checked && !singleRequired; };
            apply = Ui.Button(grant, "批准授权", delegate { Authorize(); }, Tone.Accent, Glyph.Check);
            revoke = Ui.Button(grant, "拒绝", delegate { Revoke(); }, Tone.Danger);
            demoTitle = Ui.TextLabel(demo, "本机体验助手", 16, true, Ui.Deep);
            feedback = Ui.TextLabel(demo, "", 13, false, Ui.Deep);
            connect = Ui.Button(demo, "发起申请", async delegate { await Ask(); }, Tone.Accent, Glyph.Link);
            read = Ui.Button(demo, "试读正文", async delegate { await Test("read"); }, Tone.Light);
            shot = Ui.Button(demo, "试取一帧", async delegate { await Test("capture"); }, Tone.Light);
            mutate = Ui.Button(demo, "尝试更新", async delegate
            {
                if (task != null && task.Kind == SpaceKind.Note && (boundRights & Rights.Write) != 0 &&
                    !host.Controller.State().Paused && MessageBox.Show(host, "这次试用会用示例内容替换当前便笺。继续吗？",
                        "体验助手", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
                await Test("write");
            }, Tone.Light);
            inspect = Ui.Button(demo, "查看结果", delegate { ShowAnswer(); }, Tone.Accent);
            Resize += delegate { Arrange(); };
            Bind(null);
        }

        internal void Bind(Workspace value)
        {
            ResetDemo();
            task = value;
            boundCode = null;
            granted = limited = hasRequest = false;
            boundRights = Rights.None;
            scope.Text = value == null ? "还没有正在运行的任务。" : Workspace.Label(value.Kind) + "    /    " + value.Scope;
            hints.SetToolTip(scope, scope.Text);
            guide.Text = value == null ? "请先返回工作台启动一项任务。\r\n每个任务独立授权，结束后清空临时内容。" :
                "在对话中让助手用 light_space 推送申请。\r\n核对执行账户、连接码、权限和时长后再批准。";
            if (value != null)
            {
                text.Text = value.IsLive ? "读文字和控件" : value.Kind == SpaceKind.Files ? "读文件和清单" : value.Kind == SpaceKind.Note ? "读取便笺" : "读正文和清单";
                change.Text = value.IsLive ? "切换站点和滚动" : value.Kind == SpaceKind.Files ? "新建暂存结果" : value.Kind == SpaceKind.Note ? "更新便笺" : "切换资料和滚动";
                read.Text = value.IsLive ? "试读控件" : value.Kind == SpaceKind.Files ? "读首份文件" : value.Kind == SpaceKind.Note ? "试读便笺" : "试读正文";
                mutate.Text = value.Kind == SpaceKind.Files ? "试建结果" : value.Kind == SpaceKind.Note ? "试改便笺" : "打开第 2 篇";
            }
            Arrange();
        }

        private void Arrange()
        {
            int w = Ui.L(Width), h = Ui.L(Height);
            int gap = w >= 670 ? 22 : 15;
            int low = Math.Min(188, Math.Max(111, h / 3));
            int mid = h - low - (h < 440 ? 12 : 18);
            int pad = mid >= 255 ? 20 : 11;
            grant.Place(0, 0, w, mid);
            demo.Place(0, h - low, w, low);
            proposal.Place(0, h - low, w, low);
            int inset = Math.Max(6, (low - 99) / 2);
            purpose.Place(gap, inset, w - 2 * gap, 42);
            details.Place(gap, inset + 42, w - 2 * gap, 23);
            durationLabel.Place(gap, inset + 69, 72, 28);
            minutes.Place(gap + 78, inset + 69, 100, 28);
            int offset = granted ? 78 : 192;
            limit.Place(gap + offset, inset + 68, w - 2 * gap - offset, 30);
            headline.Place(gap, pad, w - 2 * gap - 170, 29);
            code.Place(w - gap - 165, pad, 165, 29);
            scope.Place(gap, pad + 31, w - 2 * gap, 22);
            int row = Math.Max(pad + 57, (mid - 55) / 2);
            int column = (w - 2 * gap) / 3;
            bool canSee = task != null && (task.Available & Rights.View) != 0;
            view.Place(gap, row, column, 28);
            once.Place(gap + column, row, column, 28);
            text.Place(gap + (canSee ? 2 * column : 0), row, column, 28);
            change.Place(gap + (canSee ? 0 : column), row + (canSee ? 32 : 0), column, 28);
            stop.Place(gap + (canSee ? column : 2 * column), row + (canSee ? 32 : 0), column, 28);
            interact.Place(gap + 2 * column, row + 32, column, 28);
            int bottom = mid - pad - 37;
            caution.Place(gap, bottom - 6, w - 2 * gap - 238, 49);
            revoke.Place(w - gap - 229, bottom, 97, 37);
            apply.Place(w - gap - 121, bottom, 121, 37);
            guide.Place(gap, Math.Max(62, (mid - 54) / 2), w - 2 * gap, 56);
            instructions.Place(gap, bottom, 150, 37);
            int y = Math.Max(8, (low - 99) / 2);
            demoTitle.Place(gap, y, w - 2 * gap, 24);
            feedback.Place(gap, y + 25, w - 2 * gap, 24);
            connect.Place(gap, low - y - 36, 128, 36);
            int x = gap;
            foreach (var button in new[] { read, shot, mutate, inspect })
            {
                if (button == read && task != null && task.Kind == SpaceKind.Window) continue;
                if (button == shot && task != null && task.Kind == SpaceKind.Files) continue;
                button.Place(x, low - y - 36, 110, 36);
                x += 120;
            }
        }

        internal void Sync(Snapshot s, bool ready)
        {
            if (assistant != null && s.Code != demoCode && !working) ResetDemo();
            bool ours = assistant != null && s.Code != null && s.Code == demoCode;
            bool pending = task != null && s.Code != null;
            var request = s.Request;
            bool pushed = pending && request != null;
            proposal.Visible = pushed;
            demo.Visible = !pushed;
            if (s.Code != boundCode || s.Approved != granted || s.Rights != boundRights || s.OneFrame != limited)
            {
                boundCode = s.Code;
                granted = s.Approved;
                Arrange();
                boundRights = s.Rights;
                limited = s.OneFrame;
                var r = s.Approved ? s.Rights : pushed ? request.Requested : task == null ? Rights.None :
                    (task.Kind == SpaceKind.Files ? Rights.Read : Rights.View);
                view.Checked = (r & Rights.View) != 0;
                once.Checked = !view.Checked || (s.Approved ? s.OneFrame : !pushed || request.Single);
                Rights allowed = pushed ? request.Requested : task == null ? Rights.None : task.Available;
                view.Enabled = (allowed & Rights.View) != 0;
                text.Enabled = (allowed & Rights.Read) != 0;
                change.Enabled = (allowed & (Rights.Write | Rights.Navigate)) != 0;
                interact.Enabled = (allowed & Rights.Interact) != 0;
                stop.Enabled = (allowed & Rights.Stop) != 0;
                text.Checked = (r & Rights.Read) != 0;
                interact.Checked = (r & Rights.Interact) != 0;
                change.Checked = (r & (Rights.Write | Rights.Navigate)) != 0;
                stop.Checked = (r & Rights.Stop) != 0;
                if (pushed)
                {
                    purpose.Set("助手说明    " + request.Purpose);
                    hints.SetToolTip(purpose, request.Purpose);
                    details.Set("原申请    " + Coordinator.Describe(request.Requested).Replace("画面", request.Single ? "单张画面" : "多张画面") +
                        "    ·    " + request.Minutes + " 分钟" + (request.RequireAgent ? "    ·    仅限独立账户" : ""));
                    minutes.Items.Clear();
                    for (int n = 1; n <= request.Minutes; n++) minutes.Items.Add(n + " 分钟");
                    minutes.SelectedIndex = request.Minutes - 1;
                }
                else { purpose.Set(""); hints.SetToolTip(purpose, null); details.Set(""); }
                answer = null;
            }
            singleRequired = pushed && request.Single;
            once.Enabled = view.Checked && !singleRequired;
            if (pushed)
            {
                minutes.Visible = !s.Approved;
                durationLabel.Set(s.Approved ? "本次授权" : "授权时长");
                int seconds = s.Approved ? s.PairSeconds : Math.Min(s.Seconds, (minutes.SelectedIndex + 1) * 60);
                limit.Set((s.Approved ? "剩余 " : "批准后最多 ") + seconds / 60 + " 分 " + seconds % 60 + " 秒，到期断开助手");
            }
            hasRequest = pending;
            headline.Set(!pending ? "还没有连接助手" : s.Approved ? "已批准本次连接" : "请核对连接码    ·    " + s.PairSeconds + " 秒");
            code.Set(s.Code ?? "");
            caution.Set(task != null && task.IsLive && interact.Checked ? "操作可能提交数据。撤销读取也会撤销操作。" :
                pushed && stop.Checked ? "允许结束任务将清空未另存的结果。" :
                !s.Approved ? "请核对右上角连接码，只批准你发起的申请。" :
                s.Paused ? "已暂停。恢复后，助手才能继续访问。" :
                s.Rights == Rights.None ? "当前没有可用权限。你可以重新授权。" : "更改勾选后，请点击「更新授权」。");
            caution.ForeColor = !s.Approved || s.Paused ? Ui.Amber : Ui.Muted;
            caution.Visible = apply.Visible = revoke.Visible = stop.Visible = pending;
            instructions.Visible = guide.Visible = !pending;
            view.Visible = once.Visible = pending && (task.Available & Rights.View) != 0;
            text.Visible = pending && (task.Available & Rights.Read) != 0;
            change.Visible = pending && (task.Available & (Rights.Write | Rights.Navigate)) != 0;
            interact.Visible = pending && (task.Available & Rights.Interact) != 0;
            interact.Enabled = pending && text.Checked && (!pushed || (request.Requested & Rights.Interact) != 0);
            apply.Enabled = !s.Stopping && !s.Busy && (!pushed || s.PairSeconds > 0);
            apply.Set(s.Approved ? "更新授权" : "批准授权");
            revoke.Set(s.Approved ? "撤销连接" : "拒绝");
            demoTitle.Set(ours ? "本机体验助手    ·    " + demoCode : "本机体验助手");
            if (!ours)
                feedback.Set(working ? "正在连接…" : pending ? "已有助手在连接。请先核对本次申请，或拒绝后再试。" :
                    task == null ? "启动任务后可以使用。无需配置，不连接外部 AI。" :
                    !ready ? "连接器正在准备，若持续不可用请查看操作记录。" : "通过真实 MCP 连接试用授权流程。使用内置指令，不连接外部 AI。");
            else if (working) feedback.Set("等待连接器响应…");
            else if (!s.Approved) feedback.Set("请对照上下两处连接码，选择授权范围，再点击「批准授权」。");
            else if (s.Paused && (answer == null || !answer.Denied)) feedback.Set("访问已暂停。你可以试一次操作，确认被拒绝。");
            else if (answer == null) feedback.Set("选择一项操作试试。未授权的请求会被拒绝。");
            else feedback.Set(answer.Summary);
            feedback.ForeColor = answer != null && answer.Denied ? Ui.Red : Ui.Deep;
            connect.Visible = !ours;
            connect.Enabled = ready && !working && task != null && !pending && !s.Stopping;
            inspect.Visible = ours && s.Approved;
            inspect.Enabled = !working && answer != null;
            read.Visible = ours && s.Approved && (task.Available & Rights.Read) != 0;
            shot.Visible = ours && s.Approved && (task.Available & Rights.View) != 0;
            mutate.Visible = ours && s.Approved && !task.IsLive && (task.Available & (Rights.Write | Rights.Navigate)) != 0 &&
                (task.Kind != SpaceKind.Reader || task.PageCount >= 2);
            mutate.Enabled = read.Enabled = shot.Enabled = !working;
        }

        private void Authorize()
        {
            if (!hasRequest || task == null) return;
            Rights requested = Rights.None;
            if (view.Checked) requested |= Rights.View;
            if (text.Checked) requested |= Rights.Read;
            if (change.Checked) requested |= task.Kind == SpaceKind.Reader || task.Kind == SpaceKind.Browser ? Rights.Navigate : Rights.Write;
            if (interact.Checked && text.Checked) requested |= Rights.Interact;
            if (stop.Checked) requested |= Rights.Stop;
            try
            {
                host.Controller.Authorize(boundCode, requested, once.Checked,
                    !granted && proposal.Visible ? (int?)(minutes.SelectedIndex + 1) : null);
                answer = null;
                host.Report("授权已生效。只在当前任务和这一次连接中有效。");
            }
            catch (Exception ex) { host.Report(ex.Message, true); }
        }

        private void Revoke()
        {
            if (boundCode == null) return;
            bool wasGranted = granted;
            host.Controller.Revoke(boundCode);
            ResetDemo();
            host.Report(wasGranted ? "已收回助手权限。你的本地任务仍可继续。" : "已拒绝连接。");
        }

        internal async Task Ask()
        {
            var expected = task;
            if (expected == null || working || assistant != null) return;
            working = true;
            host.Sync();
            Client created = null;
            try
            {
                var pending = await Task.Run(() =>
                {
                    created = new Client();
                    return created.Tool("request_access", new { });
                });
                if (IsDisposed || task != expected) return;
                demoCode = (string)pending["code"];
                assistant = created;
                created = null;
            }
            catch (Exception ex) { host.Report(ex.Message, true); }
            finally
            {
                if (created != null) created.Dispose();
                working = false;
                host.Sync();
            }
        }

        internal async Task Test(string op)
        {
            var expected = task;
            var client = assistant;
            if (expected == null || client == null || working) return;
            working = true;
            host.Sync();
            try
            {
                var reply = await Task.Run(() => Answer.Invoke(client, op));
                if (IsDisposed || task != expected || assistant != client) return;
                host.Sync();
                if (assistant == client) answer = reply;
            }
            catch (Exception ex)
            {
                if (assistant == client && !IsDisposed) answer = new Answer { Denied = true, Summary = ex.Message, Text = ex.Message };
            }
            finally
            {
                working = false;
                host.Sync();
            }
        }

        private void ShowAnswer()
        {
            if (answer == null) return;
            using (var reader = new ResultDialog(answer)) reader.ShowDialog(host);
        }

        private void ResetDemo()
        {
            var current = assistant;
            assistant = null;
            demoCode = null;
            answer = null;
            if (current != null) current.Dispose();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed) { ResetDemo(); hints.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // A local, deterministic MCP client. All content and IDs are read through the same
    // connector used by external agents. There are no references to Workspace here.
    internal sealed class Answer
    {
        internal string Summary, Text;
        internal bool Denied;
        internal byte[] Picture;

        internal static Answer Invoke(Client client, string action)
        {
            var status = client.Tool("get_workspace_status", new { });
            if (!status.ContainsKey("workspace_id")) throw new InvalidOperationException("尚未获得本次连接授权。");
            string workspace_id = (string)status["workspace_id"], mode = (string)status["mode"];
            var task = new { workspace_id };
            if (action == "capture")
            {
                Map result;
                if (mode == "window")
                {
                    var list = (object[])client.Tool("list_windows", task)["windows"];
                    result = client.Tool("capture_window", new { workspace_id, window_id = ((Map)list[0])["window_id"] });
                }
                else result = client.Tool("capture_workspace", task);
                return new Answer { Summary = "已收到 " + result["width"] + " × " + result["height"] + " 的 PNG 画面。", Picture = (byte[])result["png"] };
            }
            if (action == "read")
            {
                string content;
                if (mode == "browser" || mode == "application")
                {
                    var data = client.Tool("inspect_controls", new { workspace_id, offset = 0 });
                    var list = (object[])data["controls"];
                    content = data["title"] + "    ·    " + list.Length + " 个可用控件\r\n\r\n" + data["text"];
                }
                else if (mode == "files")
                {
                    var names = (object[])client.Tool("list_files", task)["inputs"];
                    if (names.Length == 0) throw new InvalidOperationException("没有可供读取的输入文件。");
                    var first = client.Tool("read_file", new { workspace_id, name = names[0], source = "input" });
                    content = names[0] + "\r\n\r\n" + first["text"];
                }
                else if (mode == "reader") content = (string)client.Tool("read_page", new { workspace_id, offset = 0 })["text"];
                else
                {
                    var note = client.Tool("read_note", task);
                    content = note["title"] + "\r\n\r\n" + note["body"];
                }
                return new Answer { Summary = "已收到 " + content.Length + " 个字符。点击「查看结果」核对。", Text = content };
            }
            if (mode == "files")
            {
                string name = "试用结果-" + DateTime.Now.ToString("HHmmss") + ".md";
                string text = "# 试用结果\r\n\r\n这是本机体验助手新建的示例文本。\r\n请在工作台核对后手动另存。";
                client.Tool("write_output", new { workspace_id, name, text });
                return new Answer { Summary = "已新建暂存文本。请在工作台审阅后另存。", Text = name + "\r\n\r\n" + text };
            }
            if (mode == "reader")
            {
                // An ordinal command never receives or infers the operator's URL.
                client.Tool("open_page", new { workspace_id, page = 2 });
                return new Answer { Summary = "已切换到第二篇资料。", Text = "请返回工作台查看阅读视图。" };
            }
            string body = "这张便笺由本机体验助手通过 MCP 更新。\r\n\r\n你可以暂停助手，在工作台继续编辑，或随时撤销连接。";
            client.Tool("update_note", new { workspace_id, title = "已通过连接测试", body });
            return new Answer { Summary = "已写入示例便笺。请返回工作台核对。", Text = body };
        }
    }
}
