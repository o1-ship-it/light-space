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
        private readonly ActionButton apply, revoke, withdraw, connect, read, shot, mutate, inspect, instructions;
        private readonly CheckBox view, once, text, change, stop, interact, keyboard, menu, press;
        private readonly ToolTip hints = new ToolTip { AutoPopDelay = 15000 };
        private Workspace task;
        private string boundCode, demoCode;
        private Guid boundConnection;
        private bool granted, limited, working;
        internal bool Working { get { return working; } }
        private Rights boundRights;
        private bool showPress;
        private Client assistant;
        private Answer answer;
        private bool hasRequest, singleRequired, changing;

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
            keyboard=Ui.Check(grant,"后台按键");
            menu=Ui.Check(grant,"菜单命令");
            press=Ui.Check(grant,"无图按下");
            hints.SetToolTip(press,"仅限独立账户。按控件的身份和位置按下 Qt 复选框（含设置项），不要求截图。可能更改程序状态。");
            hints.SetToolTip(menu,"允许读取和调用当前窗口的标准菜单或已启用的 Qt 菜单，可能改动文件或提交数据。");
            hints.SetToolTip(keyboard,"仅限本次应用中列出的按键和文本选区。允许修改内容、触发命令，不使用系统键盘或剪贴板。");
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
            view.CheckedChanged += delegate { once.Enabled = view.Checked && !singleRequired; RequirePointerScope(); };
            once.CheckedChanged += delegate { RequirePointerScope(); };
            text.CheckedChanged += delegate { RequirePointerScope(); };
            interact.CheckedChanged += delegate { RequirePointerScope(); };
            apply = Ui.Button(grant, "批准授权", delegate { Authorize(); }, Tone.Accent, Glyph.Check);
            revoke = Ui.Button(grant, "拒绝", delegate { Revoke(); }, Tone.Danger);
            withdraw = Ui.Button(grant, "撤销全部", delegate { EndConnection(); }, Tone.Danger);
            hints.SetToolTip(withdraw,"收回这个助手在本任务中的全部授权，同时取消待审申请。");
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

        private void RequirePointerScope()
        {
            if (task == null || task.Kind != SpaceKind.Application) return;
            if (!text.Checked || !task.PythonProject && (!view.Checked || once.Checked || !interact.Checked)) change.Checked = false;
            if (!text.Checked || !interact.Checked) keyboard.Checked=menu.Checked=press.Checked=false;
        }

        internal void Bind(Workspace value)
        {
            ResetDemo();
            task = value;
            boundCode = null;
            boundConnection = Guid.Empty;
            granted = limited = hasRequest = false;
            boundRights = Rights.None;
            // Show the bound workspace's actual identity even during an amendment.
            scope.Text = value == null ? "还没有正在运行的任务。" :
                value.Kind == SpaceKind.Window ? "已有窗口共享 · 当前账户    /    " + value.Description + "    /    " + value.Scope :
                value.Kind == SpaceKind.Application ? value.Description :
                value.Kind == SpaceKind.Browser ? value.Description + "    /    " + value.Scope :
                Workspace.Label(value.Kind) + "    /    " + value.Scope;
            scope.ForeColor = value!=null && !value.IsAgent && (value.Kind==SpaceKind.Window || value.IsLive) ? Ui.Amber : Ui.Muted;
            hints.SetToolTip(scope, scope.Text);
            guide.Text = value == null ? "请先返回工作台启动一项任务。\r\n每个任务独立授权，结束后清空临时内容。" :
                "在对话中让助手用 light_space 推送申请。\r\n核对执行账户、连接码、权限和时长后再批准。";
            if (value != null)
            {
                interact.Text = value.Lab == null ? "填写和调用控件" : "提交程序待审";
                hints.SetToolTip(interact, value.Lab == null ? "允许填写内容、调用按钮和链接，可能提交真实数据。" :
                    "每次都要由你审阅源代码和标准输入后批准。网络没有隔离。");
                text.Text = value.PythonProject ? "读文档和运行结果" : value.Lab != null ? "读材料和运行结果" : value.Kind==SpaceKind.Window ? "读本窗控件" : value.Kind == SpaceKind.Application ? "读窗口和控件" : value.IsLive ? "读文字和控件" : value.Kind == SpaceKind.Files ? "读文件和清单" : value.Kind == SpaceKind.Note ? "读取便笺" : "读正文和清单";
                hints.SetToolTip(text, value.PythonProject ? "可查看两份临时文档、可用操作和本次运行结果。" : value.Kind == SpaceKind.Application ? "允许查看本次应用及子进程的窗口标题、切换观察窗口、读取文本和控件。" : "");
                hints.SetToolTip(change,value.PythonProject ? "仅允许提交两份已保存文件。每次运行仍要另审，网络没有隔离。" : value.Kind == SpaceKind.Application ? "允许单击、右键、双击、移动、同窗拖动和滚轮。需要多次取图、读取和操作控件。" : "");
                change.Text = value.PythonProject ? "提交程序待审" : value.Lab != null ? "生成暂存报告" : value.Kind == SpaceKind.Application ? "指针操作" : value.IsLive ? "切换站点和滚动" : value.Kind == SpaceKind.Files ? "新建暂存结果" : value.Kind == SpaceKind.Note ? "更新便笺" : "切换资料和滚动";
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
            headline.Place(gap, pad, w - 2 * gap - (changing ? 275 : 170), 29);
            withdraw.Place(w - gap - 268, pad - 2, 98, 32);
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
            interact.Place(gap + (task != null && task.Lab != null ? 0 : 2 * column), row + 32, column, 28);
            if(task!=null && task.Kind==SpaceKind.Application)
            {
                int slot=(w-2*gap)/4;
                view.Place(gap,row,slot,28);
                once.Place(gap+slot,row,slot,28);
                text.Place(gap+2*slot,row,slot,28);
                interact.Place(gap+3*slot,row,slot,28);
                if (showPress) slot=(w-2*gap)/5;
                change.Place(gap,row+32,slot,28);
                keyboard.Place(gap+slot,row+32,slot,28);
                menu.Place(gap+2*slot,row+32,slot,28);
                press.Place(gap+3*slot,row+32,slot,28);
                stop.Place(gap+(showPress?4:3)*slot,row+32,slot,28);
            }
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
            bool project = task != null && task.PythonProject;
            Rights act = task != null && task.Lab != null ? Rights.Execute : Rights.Interact;
            Rights modify = project ? Rights.Execute : Rights.Write | Rights.Navigate | Rights.Pointer;
            proposal.Visible = pushed;
            demo.Visible = !pushed;
            if (s.LocalId != boundConnection || s.Code != boundCode || s.Approved != granted || s.Rights != boundRights || s.OneFrame != limited)
            {
                boundCode = s.Code;
                boundConnection = s.LocalId;
                changing=s.Changing;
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
                change.Enabled = (allowed & modify) != 0;
                interact.Enabled = (allowed & act) != 0;
                stop.Enabled = (allowed & Rights.Stop) != 0;
                text.Checked = (r & Rights.Read) != 0;
                interact.Checked = (r & act) != 0;
                change.Checked = (r & modify) != 0;
                stop.Checked = (r & Rights.Stop) != 0;
                keyboard.Checked=(r & Rights.Keyboard)!=0;
                menu.Checked=(r & Rights.Menu)!=0;
                press.Checked=(r & Rights.Press)!=0;
                if (pushed)
                {
                    purpose.Set("助手说明    " + request.Purpose);
                    hints.SetToolTip(purpose, request.Purpose);
                    string scopes=Coordinator.Describe(request.Requested);
                    if ((request.Requested & Rights.View)!=0)
                        scopes=(request.Single ? "单张" : "多张")+scopes;
                    string identity = task.Kind==SpaceKind.Window ? "已有窗口共享" :
                        request.RequireAgent ? "仅限独立账户" :
                        task.IsLive && !task.IsAgent ? "同账户后台" : "";
                    details.Set((s.Changing ? "新增    "+(request.Requested==s.Rights ? "多次取图" : Coordinator.Describe(request.Requested & ~s.Rights))+"    ·    合计    " : "原申请    ") + scopes +
                        "    ·    " + request.Minutes + " 分钟" + (identity=="" ? "" : "    ·    "+identity));
                    hints.SetToolTip(details,details.Text);
                    minutes.Items.Clear();
                    for (int n = 1; n <= request.Minutes; n++) minutes.Items.Add(n + " 分钟");
                    minutes.SelectedIndex = request.Minutes - 1;
                }
                else { purpose.Set(""); hints.SetToolTip(purpose, null); details.Set(""); }
                answer = null;
            }
            singleRequired = pushed && request.Single;
            once.Enabled = view.Checked && !singleRequired;
            bool allowKeyboard=pushed && (request.Requested & task.Available & Rights.Keyboard)!=0;
            bool allowMenu=pushed && (request.Requested & task.Available & Rights.Menu)!=0;
            bool allowPress=pushed && (request.Requested & task.Available & Rights.Press)!=0;
            if (showPress!=allowPress) { showPress=allowPress; Arrange(); }
            press.Visible=allowPress;
            press.Enabled=allowPress && text.Checked && interact.Checked;
            if (!press.Enabled) press.Checked=false;
            keyboard.Visible=allowKeyboard;
            menu.Visible=allowMenu;
            menu.Enabled=allowMenu && text.Checked && interact.Checked;
            if (!menu.Enabled) menu.Checked=false;
            keyboard.Enabled=allowKeyboard && text.Checked && interact.Checked;
            if (!keyboard.Enabled) keyboard.Checked=false;
            if (task != null && task.Kind == SpaceKind.Application)
            {
                change.Enabled = project ? pushed && (request.Requested & Rights.Execute)!=0 && text.Checked &&
                    (s.Changing || (s.Rights & Rights.Execute)!=0) : pushed && (request.Requested & Rights.Pointer) != 0 &&
                    view.Checked && !once.Checked && text.Checked && interact.Checked;
                if (!change.Enabled) change.Checked = false;
            }
            if (pushed)
            {
                minutes.Visible = !s.Approved;
                durationLabel.Set(s.Approved ? "本次授权" : "授权时长");
                int seconds = s.Approved ? s.PairSeconds : Math.Min(s.GrantCapSeconds, (minutes.SelectedIndex + 1) * 60);
                limit.Set((s.Approved ? "剩余 " : "批准后最多 ") + seconds / 60 + " 分 " + seconds % 60 + " 秒，到期断开助手");
            }
            hasRequest = pending;
            headline.Set(!pending ? "还没有连接助手" : s.Changing ? "追加权限    ·    "+s.PairSeconds+" 秒" : s.Approved ? "已批准本次连接" : "请核对连接码    ·    " + s.PairSeconds + " 秒");
            code.Set(s.Code ?? "");
            bool windowChange = s.Changing && task != null && task.Kind == SpaceKind.Window && text.Checked;
            caution.Set(project && change.Checked ? "仅提交已保存的两份文件。运行须另审，网络未隔离。" : allowPress && press.Checked ? (s.Changing ? "拒绝追加后恢复原权限。" : "")+
                "无图按下含 Qt 设置项。"+(menu.Checked || keyboard.Checked || change.Checked ?
                    "组合操作可修改或提交数据。" : "可改变程序状态。") :
                windowChange ? (interact.Checked ?
                "当前账户操作原窗口，可能保存或提交。拒绝保留原权限。" :
                "当前账户读取原窗口控件，可能含未显示全文。拒绝保留原权限。") :
                s.Changing ? "原授权暂挂。拒绝新增将恢复原权限，批准后也不延长原截止时间。" :
                task!=null && task.Kind==SpaceKind.Window && interact.Checked ? "以当前账户操作真实窗口，按钮可能保存、提交或打开对话框。" :
                menu.Checked && keyboard.Checked ? "按键和菜单可修改文件或提交数据。请核对用途。" :
                menu.Checked ? "菜单命令可能修改文件或提交数据，请核对用途。" :
                keyboard.Checked ? "按键可编辑文字或触发命令。仅限本任务窗口。" :
                task != null && task.Kind == SpaceKind.Application && change.Checked ? "允许点击、拖动和滚动。每张图只能操作一次。" :
                task != null && task.Kind == SpaceKind.Application && view.Checked && text.Checked && !once.Checked ?
                    "允许查看本任务多个窗口的画面及内容。" :
                task != null && task.Lab != null && interact.Checked ? "程序须另行审核。网络未隔离。" :
                task != null && task.IsLive && interact.Checked ? "操作可能提交数据。撤销读取也会撤销操作。" :
                pushed && stop.Checked ? "允许结束任务将清空未另存的结果。" :
                !s.Approved ? "请核对右上角连接码，只批准你发起的申请。" :
                s.Paused ? "已暂停。恢复后，助手才能继续访问。" :
                s.Rights == Rights.None ? "当前没有可用权限。你可以重新授权。" : "更改勾选后，请点击「更新授权」。");
            caution.ForeColor = !s.Approved || s.Paused ? Ui.Amber : Ui.Muted;
            caution.Visible = apply.Visible = revoke.Visible = stop.Visible = pending;
            instructions.Visible = guide.Visible = !pending;
            view.Visible = once.Visible = pending && (task.Available & Rights.View) != 0;
            Rights offered = !pending ? Rights.None : s.Changing ? task.Requestable & request.Requested : task.Available;
            text.Visible = pending && (offered & Rights.Read) != 0;
            change.Visible = pending && ((task.Available & (Rights.Write | Rights.Navigate)) != 0 ||
                pushed && ((task.Available & Rights.Pointer) != 0 || project && (request.Requested & Rights.Execute)!=0));
            interact.Visible = pending && (offered & act) != 0;
            interact.Enabled = pending && text.Checked && (!pushed || (request.Requested & act) != 0);
            apply.Enabled = !s.Stopping && !s.Busy && (!pushed || s.PairSeconds > 0);
            apply.Set(windowChange ? (interact.Checked ? "批准操作" : "批准读取") : s.Changing ? "批准变更" : s.Approved ? "更新授权" : "批准授权");
            withdraw.Visible = pending && s.Changing;
            revoke.Set(s.Changing ? "拒绝新增" : s.Approved ? "撤销连接" : "拒绝");
            demoTitle.Set(ours ? "本机体验助手    ·    " + demoCode : "本机体验助手");
            if (!ours)
                feedback.Set(working ? "正在连接…" : pending ? "已有助手在连接。请先核对本次申请，或拒绝后再试。" :
                    task == null ? "启动任务后可以使用。无需配置，不连接外部 AI。" :
                    task.Lab != null ? "在对话中让助手用 light_space 申请实验室权限，再到这里核对。" :
                    !ready ? "连接器正在准备，若持续不可用请查看操作记录。" : "通过真实 MCP 连接试用授权流程。使用内置指令，不连接外部 AI。");
            else if (working) feedback.Set("等待连接器响应…");
            else if (!s.Approved) feedback.Set("请对照上下两处连接码，选择授权范围，再点击「批准授权」。");
            else if (s.Paused && (answer == null || !answer.Denied)) feedback.Set("访问已暂停。你可以试一次操作，确认被拒绝。");
            else if (answer == null) feedback.Set("选择一项操作试试。未授权的请求会被拒绝。");
            else feedback.Set(answer.Summary);
            feedback.ForeColor = answer != null && answer.Denied ? Ui.Red : Ui.Deep;
            connect.Visible = !ours && (task == null || task.Programs == null);
            connect.Enabled = ready && !working && task != null && task.Programs == null && !pending && !s.Stopping;
            inspect.Visible = ours && s.Approved;
            inspect.Enabled = !working && answer != null;
            read.Visible = ours && s.Approved && task.Kind!=SpaceKind.Window && (task.Available & Rights.Read) != 0;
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
            if (press.Checked && press.Enabled) requested |= Rights.Press;
            if (menu.Checked && menu.Enabled) requested |= Rights.Menu;
            if (keyboard.Checked && keyboard.Enabled) requested |= Rights.Keyboard;
            if (change.Checked && change.Enabled) requested |= task.PythonProject ? Rights.Execute : task.Kind == SpaceKind.Application ? Rights.Pointer : task.Kind == SpaceKind.Reader || task.Kind == SpaceKind.Browser ? Rights.Navigate : Rights.Write;
            if (interact.Checked && text.Checked) requested |= task.Lab != null ? Rights.Execute : Rights.Interact;
            if (stop.Checked) requested |= Rights.Stop;
            try
            {
                host.Controller.Authorize(boundCode, requested, once.Checked,
                    !granted && proposal.Visible ? (int?)(minutes.SelectedIndex + 1) : null,
                    changing && task.Kind == SpaceKind.Window && text.Visible && text.Checked);
                answer = null;
                host.Report("授权已生效。只在当前任务和这一次连接中有效。");
            }
            catch (Exception ex) { host.Report(ex.Message, true); }
        }

        private void Revoke()
        {
            if (boundCode == null) return;
            if (changing)
            {
                bool timedOut;
                if (!host.Controller.DeclineChange(boundCode,out timedOut))
                {
                    host.Report("申请已变化，未拒绝。请核对当前授权。",true);
                    return;
                }
                host.Report(timedOut ? "变更申请已过期。原有权限和截止时间不变。" :
                    "已拒绝变更。原有权限不增加，到期时间不变。");
                return;
            }
            EndConnection();
        }

        private void EndConnection()
        {
            bool active=host.Controller.State().Busy;
            string reason;
            if (!host.Controller.RevokeConnection(boundConnection,out reason))
            {
                host.Report("连接已变化，未撤销其他连接。请核对当前授权。",true);
                return;
            }
            ResetDemo();
            host.Report(reason=="expired" ? "申请或授权已到期。" :
                reason=="revoked" ? (active ? "权限已收回。已发送的操作可能生效，请先核对结果。" :
                    "已收回助手权限。你的本地任务仍可继续。") : "已拒绝连接。");
        }

        internal async Task Ask()
        {
            var expected = task;
            if (expected == null || working || assistant != null) return;
            working = true;
            host.Sync();
            bool paired = host.Paired;
            Client created = null;
            try
            {
                var pending = await Task.Run(() =>
                {
                    created = new Client();
                    if (expected.IsLive && paired)
                        return created.Tool("request_access", new { mode=expected.Mode, purpose="本机体验助手",
                            permissions=new[]{"read","view"}, duration_minutes=2, one_frame=true, require_agent=expected.IsAgent });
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
