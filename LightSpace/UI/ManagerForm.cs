using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LightSpace
{
    // Only display the identity bound to a running task, never an assistant's request text.
    internal sealed class ExecutionBadge : Surface
    {
        private readonly Label caption;
        internal int LogicalWidth { get; private set; }

        internal ExecutionBadge()
        {
            Radius = 9;
            caption = Ui.TextLabel(this, "", 13, true);
            caption.AccessibleName = "任务执行账户";
            caption.TextAlign = ContentAlignment.MiddleCenter;
            Resize += delegate { caption.Bounds = ClientRectangle; };
            Visible = false;
        }

        internal void Bind(Workspace task)
        {
            if (task == null)
            {
                Visible = false;
                caption.Text = "";
                return;
            }
            bool limited = !task.IsAgent && task.Kind == SpaceKind.Files;
            caption.Text = task.IsAgent ? "独立账户  ·  LightSpaceAgent" : limited ? "当前账户  ·  受限令牌" : "当前账户";
            LogicalWidth = task.IsAgent ? 206 : limited ? 151 : 81;
            Fill = task.IsAgent ? Ui.Soft : Ui.Hex(0xe4eaee);
            caption.ForeColor = task.IsAgent ? Ui.Deep : Ui.Muted;
            Visible = true;
            Invalidate(true);
        }
    }

    internal sealed class ManagerForm : Form
    {
        // Keep local preview, approvals, history and demo client bound to their
        // task. Changing the visible pane never transfers a client or a grant.
        private sealed class Pane
        {
            internal readonly Coordinator Owner;
            internal readonly ApprovalNotice Notice=new ApprovalNotice();
            internal readonly WorkView Work;
            internal readonly AccessView Access;
            internal readonly HistoryView History;
            internal Workspace Bound;
            internal Pane(ManagerForm host, Coordinator owner)
            {
                Owner = owner;
                Work = host.Add(new WorkView(host) { Visible = false });
                Access = host.Add(new AccessView(host) { Visible = false });
                History = host.Add(new HistoryView(host) { Visible = false });
            }
            internal void Bind(Workspace value)
            {
                Bound = value;
                Work.Bind(value);
                Access.Bind(value);
            }
        }

        private Pane current, other;
        private readonly Coordinator initial;
        internal Coordinator Controller { get { return current == null ? initial : current.Owner; } }
        internal bool Paired { get { return other != null && other.Owner.State().Space != null; } }
        private readonly AccessServer server;
        private readonly Rail rail;
        private readonly Home home;
        private readonly SetupRequest setup;
        internal WorkView Work { get { return current.Work; } }
        internal AccessView Access { get { return current.Access; } }
        private HistoryView history { get { return current.History; } }
        private readonly Surface bar;
        private readonly Label heading, summary, status;
        private readonly ExecutionBadge identity;
        private readonly ActionButton pause, stop, jump;
        private readonly Timer timer = new Timer { Interval = 400 };
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Icon logo;
        private NotifyIcon tray;
        private ContextMenuStrip trayMenu;
        private ToolStripMenuItem trayPause, trayStop;
        private string message;
        private long messageUntil;
        private bool error, closing, building, stopping, cancelBuild, syncing;
        private int tab;
        private bool changedPane, combining;
        private SpaceKind? retryAsAgent;

        internal ManagerForm(Coordinator owner, AccessServer endpoint)
        {
            initial = owner;
            server = endpoint;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            Font = Ui.Face(14);
            Text = "轻境  ·  LightSpace";
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Ui.Paper;
            ForeColor = Ui.Ink;
            logo = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Icon = logo;
            var area = Screen.PrimaryScreen.WorkingArea.Size;
            MinimumSize = SizeFromClientSize(Ui.Size(788, 466));
            ClientSize = Ui.Size(Math.Max(788, Math.Min(1036, Ui.L(area.Width) - 52)),
                Math.Max(466, Math.Min(688, Ui.L(area.Height) - 74)));
            rail = this.Add(new Rail(this));
            heading = Ui.TextLabel(this, "工作台", 26, true);
            identity = this.Add(new ExecutionBadge());
            summary = Ui.TextLabel(this, "", 14, false, Ui.Muted);
            pause = Ui.Button(this, "暂停助手", delegate { TogglePause(); }, Tone.Normal, Glyph.Pause);
            stop = Ui.Button(this, "立即停止", delegate { EndTask(); }, Tone.Danger, Glyph.Stop);
            home = this.Add(new Home(this));
            setup = this.Add(new SetupRequest(this){ Visible=false });
            current = new Pane(this, owner);
            bar = this.Add(new Surface());
            status = Ui.TextLabel(bar, "", 13, false, Ui.Muted);
            jump = Ui.Button(bar, "", delegate { Navigate(tab == 1 ? 0 : 1); }, Tone.Quiet, Glyph.Next);
            Resize += delegate { Arrange(); };
            Shown += delegate { Arrange(); Sync(); timer.Start(); };
            FormClosing += delegate { closing = true; timer.Stop(); if (tray != null) tray.Visible = false; };
            timer.Tick += delegate { Sync(); };
            owner.Record("管理器已打开，等待你选择任务");
            Arrange();
            Sync();
        }

        private void Arrange()
        {
            if (WindowState == FormWindowState.Minimized || closing) return;
            int w = Ui.L(ClientSize.Width), h = Ui.L(ClientSize.Height);
            int side = w >= 950 ? 186 : 158;
            int gap = w >= 950 ? 32 : 20;
            int top = h >= 590 ? 105 : 84;
            int x = side + gap, width = w - x - gap;
            rail.Place(0, 0, side, h);
            bool compact = width < 622;
            int titleWidth = compact ? 138 : 157;
            heading.Font = Ui.Face(compact ? 23 : 26, true);
            heading.Place(x - 2, top / 2 - 33, titleWidth, 40);
            identity.Place(x + titleWidth, top / 2 - 28, identity.LogicalWidth, 30);
            summary.Place(x, top / 2 + 8, width, 26);
            pause.Place(w - gap - 237, top / 2 - 26, 112, 37);
            stop.Place(w - gap - 115, top / 2 - 26, 115, 37);
            pause.BringToFront();
            stop.BringToFront();
            int content = h - top - 54;
            foreach (Control c in new Control[] { home, setup, Work, Access, history }) c.Place(x, top, width, content);
            bar.Place(x, h - 50, width, 44);
            status.Place(0, 1, width - 140, 42);
            jump.Place(width - 137, 4, 137, 36);
        }

        internal void Navigate(int index)
        {
            if (index < 0 || index > 2 || closing) return;
            if (index != tab && !error) message = null;
            tab = index;
            for (int i = 0; i < 3; i++)
            {
                var button = rail.Navigation[i];
                button.Style = i == tab ? Tone.RailActive : Tone.Rail;
                button.Invalidate();
            }
            Sync();
        }

        private void Swap(bool authorize)
        {
            current.Work.HideViewer();
            current.Work.Visible = current.Access.Visible = current.History.Visible = false;
            var old = current;
            current = other;
            other = old;
            changedPane = true;
            tab = authorize ? 1 : 0;
            message = null;
            error = false;
            retryAsAgent = null;
        }

        private bool CanSwap
        {
            get { return !building && !stopping && !closing && !Work.Working && !Access.Working; }
        }

        private async void ChoosePair()
        {
            if (combining || Paired || Controller.State().Space != null) return;
            Options browser, application;
            using (var sheet = new LiveDialog(true,true))
            {
                if (sheet.ShowDialog(this)!=DialogResult.OK) return;
                browser = sheet.Choices;
            }
            using (var sheet = new LiveDialog(false,true))
            {
                if (sheet.ShowDialog(this)!=DialogResult.OK) return;
                application = sheet.Choices;
            }
            combining = true;
            try
            {
                await BeginTask(browser);
                if (!closing && !stopping && Controller.State().Space != null) await BeginTask(application);
            }
            finally { combining = false; Sync(); }
        }

        internal void PairCommand()
        {
            if (!CanSwap) return;
            var active = Controller.State().Space;
            var next = other == null ? null : other.Owner.State();
            if (next != null && (next.Space != null || next.Code != null))
            {
                Swap(next.Code != null && !next.Approved);
                Sync();
            }
            else if (active == null) ChoosePair();
            else if (active.IsLive) Choose(active.Kind == SpaceKind.Application ? SpaceKind.Browser : SpaceKind.Application);
        }

        internal void Sync()
        {
            if (closing || IsDisposed || syncing) return;
            syncing = true;
            try
            {
                var s = Controller.State();
                if (other == null && server.Other != null && server.Other.State().Code != null)
                    other = new Pane(this,server.Other);
                var second = other == null ? null : other.Owner.State();
                if (s.Code!=null || s.Starting) idleCloseAt=0;
                if (temporaryRequest && second==null)
                {
                    if (temporaryPeer==Guid.Empty && s.Code!=null) temporaryPeer=s.LocalId;
                    // The isolated copy is dedicated to one local decision. Pending
                    // amendments keep the same identity and must not tear it down.
                    if (temporaryPeer!=Guid.Empty && s.Code==null && !s.Starting && !s.Stopping && !s.Busy)
                    {
                        CloseAfterStatus();
                        return;
                    }
                }
                if (waitingInTray && clock.ElapsedMilliseconds>15000 && s.Code==null && s.Space==null &&
                    !s.Starting && (second==null || second.Code==null && second.Space==null && !second.Starting))
                {
                    CloseAfterStatus();
                    return;
                }
                if (second != null && second.Space == null && other.Bound != null) other.Bind(null);
                if (s.Space == null && s.Code == null && !s.Starting && !s.Stopping && CanSwap && second != null &&
                    (second.Space != null || second.Code != null || Controller != initial && !second.Stopping))
                {
                    if (current.Bound != null) current.Bind(null);
                    Swap(false);
                    second = other.Owner.State();
                    s = Controller.State();
                }
                var task = s.Space;
                bool paired = second != null && (second.Space != null || second.Code != null);
                bool otherPending = paired && second.Code != null && !second.Approved;
                bool cleanupError = s.CleanupFailed || second != null && second.CleanupFailed;
                bool active = task != null, pending = s.Code != null && !s.Approved;
                bool loading = s.Starting || building, ending = s.Stopping || stopping;
                if (pending && s.Code != displayedCode)
                {
                    // Never show a previous grant's success banner on a new decision.
                    message = null;
                    error = false;
                }
                displayedCode=pending ? s.Code : null;
                bool review = Review(s)!=null, otherReview = Review(second)!=null;
                if (pending || review) NotifyRequest(current,s);
                if (otherPending || otherReview) NotifyRequest(other,second);
                if (!pending && !otherPending && !review && !otherReview)
                {
                    lastAlert=null;
                    if (Visible && tray!=null && tray.Visible) tray.Visible=false;
                }
                if (current.Bound != task || changedPane)
                {
                    changedPane = false;
                    identity.Bind(task);
                    Arrange();
                    if (current.Bound != task) current.Bind(task);
                    if (task == null)
                    {
                        tab = 0;
                        message = s.LastStop;
                        messageUntil = clock.ElapsedMilliseconds + 12000;
                        error = true;
                    }
                }
                for (int i = 0; i < 3; i++)
                {
                    var b = rail.Navigation[i];
                    var style = i == tab ? Tone.RailActive : Tone.Rail;
                    if (b.Style != style) { b.Style = style; b.Invalidate(); }
                }
                rail.Navigation[1].Set(pending ? "待授权  •" : "连接授权");
                // Visible returns false for children of a hidden form.
                bool preparing = !active && pending && s.Request!=null;
                setup.Visible = preparing && tab!=2;
                setup.Enabled = !loading && !ending;
                if (preparing) setup.UpdateRequest(s);
                home.Visible = tab == 0 && !active && !preparing;
                home.Enabled = !loading && !ending && !cleanupError && !paired;
                rail.Pair.Visible = active ? task.IsLive : !loading && !ending && (preparing ? paired : !paired);
                if (!active)
                {
                    rail.Pair.Set("浏览器＋应用");
                    rail.Pair.Style = Tone.Rail;
                    rail.Pair.Symbol = Ui.L(rail.Width) >= 175 ? Glyph.Application : Glyph.None;
                }
                rail.Pair.Enabled = CanSwap && !ending && (second == null || !second.Stopping && !second.Starting &&
                    (!cleanupError || paired));
                if (active && task.IsLive || preparing && paired)
                {
                    bool appSelected=active ? task.Kind==SpaceKind.Application : s.Request.Mode=="application";
                    string target = appSelected ? "浏览器" : "应用";
                    rail.Pair.Set(otherReview ? target+"待审" : otherPending ? target + "待授权" : paired ? "切到" + target : "加开" + target);
                    rail.Pair.Style = otherPending || otherReview ? Tone.RailActive : Tone.Rail;
                    rail.Pair.Symbol = appSelected ? Glyph.Globe : Glyph.Application;
                }
                stop.Set(paired && !loading ? "停止当前" : "立即停止");
                Work.Visible = tab == 0 && active;
                Access.Visible = tab == 1 && !preparing;
                history.Visible = tab == 2;
                pause.Visible = active;
                pause.Enabled = !ending;
                pause.Symbol = s.Paused ? Glyph.Play : Glyph.Pause;
                pause.Set(s.Paused ? "恢复助手" : "暂停助手");
                stop.Visible = active || loading || ending;
                stop.Enabled = !ending && !cancelBuild;
                if (tray != null)
                {
                    trayPause.Enabled = active && !ending;
                    trayPause.Text = pause.Text;
                    trayStop.Text = stop.Text;
                    trayStop.Enabled = stop.Enabled && (active || loading);
                    string next = active ? "轻境 · " + Workspace.Label(task.Kind) + (task.IsAgent ? " · 独立账户" : " · 当前账户") +
                        (pending ? " · 待授权" : s.Paused ? " · 已暂停助手" : "") : preparing ? "轻境 · 有待处理的申请，双击查看" : "轻境 · 待机";
                    if (review || otherReview) next += " · 程序待审";
                    if (paired) next += otherPending ? " · 另一任务待授权" : " · 两项运行中";
                    if (tray.Text != next) tray.Text = next;
                }
                string state = active ? (s.Paused ? "已由你接管" : s.Approved ? "已授权助手" : pending ? "等待确认" : "未连接助手") : "待机";
                string total = s.Seconds / 60 + ":" + (s.Seconds % 60).ToString("00");
                heading.Set(tab == 1 ? "连接授权" : tab == 2 ? "操作记录" : active ? Workspace.Label(task.Kind) : "工作台");
                summary.Set(ending ? "正在撤销授权并清理任务进程…" : loading ? "正在创建本次任务…" :
                    active ? (task.Lab != null ? LabSpec.Label(task.Engine) + "    ·    " : tab == 0 ? "" : Workspace.Label(task.Kind) + "    ·    ") + state + "    ·    任务剩余 " + total +
                        (s.Busy ? "    ·    处理中" : "") :
                    tab == 2 ? "查看本次运行的任务、授权和访问事件" : tab == 1 ? "每个任务单独授权，随时可以收回。" :
                    "可选独立账户、同账户后台或共享已有窗口。每项单独授权。");
                summary.ForeColor = s.Seconds <= 60 && active ? Ui.Amber : Ui.Muted;
                if (pending && s.Changing)
                {
                    summary.Set("申请追加权限    ·    核对码 "+s.Code+"    ·    剩余 "+s.PairSeconds+" 秒");
                    summary.ForeColor=Ui.Amber;
                }
                if (preparing && tab!=2)
                {
                    heading.Set("收到申请");
                    summary.Set(loading ? "正在启动，请稍候…" : error && message!=null ?
                        "准备未完成，请查看下方的错误提示。" : "核对连接码和用途，确认是你发起的任务。");
                }
                jump.Visible = !preparing && (active || tab != 0);
                jump.Set(tab == 1 ? "返回工作台" : pending ? "核对并授权" : "连接授权");
                string line = "按需启动    ·    当前没有运行中的任务";
                Color color = Ui.Muted;
                if (active) line = task.Kind == SpaceKind.Window ? "只共享选定窗口    ·    前台时不操作控件    ·    停止后保留原应用" :
                    "停止任务或任务到期会清空临时内容，请先另存结果。";
                if (active && task.Kind == SpaceKind.Reader) line = task.IsAgent ?
                    "内置阅读器    ·    只显示静态正文，不运行网页脚本" :
                    "独立 Edge 只展示静态内容    ·    退出任务清除临时配置";
                if (active && task.IsLive) line = task.Kind == SpaceKind.Browser ?
                    "全新浏览器配置    ·    网页可运行脚本    ·    连接授权只管理 light_space" :
                    task.IsAgent ? "独立账户运行    ·    未隔离网络    ·    停止时关闭任务进程" :
                    "当前账户的文件权限仍有效    ·    停止时会关闭后台程序";
                if (active && task.Lab != null) line = task.Engine == "documents" ?
                    "报告只暂存到任务结束，请在「待保存」中另存。" : "只运行可信代码，网络未隔离。任务结束前请另存结果。";
                if (message != null && clock.ElapsedMilliseconds < messageUntil) { line = message; color = error ? Ui.Red : Ui.Accent; }
                if (review && !(error && clock.ElapsedMilliseconds < messageUntil))
                {
                    line = "收到程序，请到工作台「审核程序」核对源代码和输入。";
                    color = Ui.Amber;
                }
                if (pending && !preparing && tab != 1)
                {
                    line = s.Request == null ? "收到连接请求，请在「连接授权」核对。" :
                        "待授权    " + Coordinator.Describe(s.Request.Requested) + "    ·    " + s.Request.Minutes + " 分钟";
                    color = Ui.Accent;
                }
                if (pending && tab == 1 && !preparing && !(error && clock.ElapsedMilliseconds < messageUntil))
                {
                    line = s.Changing ? "待确认。原权限已暂挂，批准也不会延长原截止时间。" : "请核对连接码和权限。尚未授权。";
                    color = Ui.Amber;
                }
                if (paired && !pending && !review && (message == null || clock.ElapsedMilliseconds >= messageUntil))
                {
                    var label = (second.Space!=null ? second.Space.Mode : second.Request.Mode)=="browser" ? "浏览器" : "应用";
                    line = label + (otherPending ? "等待授权，请在左侧切换核对" :
                        second.Paused ? "的助手已暂停" : second.Approved ? "在后台运行 · 已授权" : "在后台运行 · 未授权") +
                        (second.Space==null ? "" : "    /    " + second.Seconds / 60 + ":" + (second.Seconds % 60).ToString("00"));
                    if (otherPending) color = Ui.Accent;
                }
                if (paired && tab == 1 && pending && second.Approved)
                {
                    line = "两项都授权后，同一助手可以在两边传递已读内容。";
                    color = Ui.Amber;
                }
                if (preparing)
                {
                    // A new request or launch clears message. Keep a failed setup visible until then.
                    if (loading) line="正在启动任务，请稍候。启动后还需核对授权。";
                    else if (error && message!=null) { line=message; color=Ui.Red; }
                    else line="请先核对目标和权限。点击批准后才允许访问。";
                }
                if (cleanupError) { line = "部分任务进程未确认清理。请退出后检查，暂不启动新任务。"; color = Ui.Red; }
                status.Set(line);
                status.ForeColor = color;
                Access.Sync(s, server.Available);
                if (tab == 2) history.Sync(s);
                if (active) Work.Sync(s, !combining && tab == 0 && Visible && WindowState != FormWindowState.Minimized && Enabled);
            }
            finally { syncing = false; }
        }

        internal void Report(string text, bool failed = false)
        {
            if (closing || IsDisposed) return;
            message = text;
            messageUntil = clock.ElapsedMilliseconds + (failed ? 12500 : 4600);
            error = failed;
            Sync();
        }

        internal void Choose(SpaceKind kind)
        {
            if (kind == SpaceKind.Lab)
            {
                using (var sheet = new LabDialog())
                    if (sheet.ShowDialog(this) == DialogResult.OK) StartChosen(sheet.Choices);
                return;
            }
            if (kind == SpaceKind.Application || kind == SpaceKind.Browser)
            {
                var state=Controller.State();
                var request=state.Space==null ? state.Request : null;
                string grant=request!=null && (request.AppName!=null || request.BrowserEngine!=null) ? state.Code : null;
                using (var sheet = new LiveDialog(kind == SpaceKind.Browser,false,request,grant))
                {
                    if (sheet.ShowDialog(this)!=DialogResult.OK) return;
                    if (request!=null && state.Code!=Controller.State().Code)
                    {
                        Report("原申请已过期或已更换，请重新核对连接码。",true);
                        return;
                    }
                    StartChosen(sheet.Choices,grant);
                }
                return;
            }
            using (var sheet = new TaskDialog(kind))
            {
                if (retryAsAgent == kind) sheet.RetryWithAgent();
                var state=Controller.State();
                string grant=null;
                if(kind==SpaceKind.Window && state.Space==null && state.Request!=null)
                {
                    grant=state.Code;
                    sheet.ConfirmShare(state.Request,grant);
                }
                if (sheet.ShowDialog(this) == DialogResult.OK) StartChosen(sheet.Choices,grant);
            }
        }

        private async void StartChosen(Options options,string code=null) { await BeginTask(options,code); }

        internal async Task BeginTask(Options options,string code=null)
        {
            if (building || stopping || closing) return;
            var first = Controller.State();
            if (first.Space != null)
            {
                bool complementary = first.Space.Kind == SpaceKind.Application && options.Kind == SpaceKind.Browser ||
                    first.Space.Kind == SpaceKind.Browser && options.Kind == SpaceKind.Application;
                if (!CanSwap || !complementary || Paired || first.Stopping || first.CleanupFailed)
                {
                    Report("可同时运行一个浏览器和一个应用，请先核对当前任务。", true);
                    return;
                }
                if (other == null) other = new Pane(this, server.EnablePair());
                Swap(false);
            }
            var target = Controller;
            building = true;
            cancelBuild = false;
            message = null;
            Navigate(0);
            try
            {
                await Task.Run(() => target.Start(options,code));
                retryAsAgent = null;
                if (closing || IsDisposed) return;
                if (cancelBuild) await Task.Run(() => target.Stop("已取消启动"));
                else
                {
                    Navigate(target.State().Code == null || code!=null ? 0 : 1);
                    if (options.Kind == SpaceKind.Note && !options.UseAgent && options.Minutes == 3)
                        Report("当前账户体验已启动。点击右下角「连接授权」，试用本机助手。");
                }
            }
            catch (Exception ex)
            {
                if (cancelBuild) return;
                retryAsAgent = options.UseAgent ? (SpaceKind?)options.Kind : null;
                if (Paired && first.Space!=null) Swap(false);
                Report((options.UseAgent ? "独立账户任务未启动。" : "") + ex.Message, true);
            }
            finally
            {
                building = cancelBuild = false;
                Sync();
            }
        }

        internal void TogglePause()
        {
            var snapshot = Controller.State();
            if (snapshot.Space == null) return;
            Controller.Pause(!snapshot.Paused);
            Report(snapshot.Paused ? "已恢复助手访问。" :
                snapshot.Busy ? "已暂停新操作。已发送的操作可能生效，请先核对结果。" :
                "已暂停助手的新操作，你可以继续在本机处理。");
        }

        internal async void EndTask()
        {
            if (closing || stopping) return;
            if (building) cancelBuild = true;
            stopping = true;
            Sync();
            try
            {
                var target = Controller;
                await Task.Run(() => target.Stop("用户已停止任务"));
                if (closing || IsDisposed) return;
                Navigate(0);
                Report(building ? "正在取消启动。" : "任务已停止，已撤销本次授权。");
            }
            catch (Exception ex) { Report(ex.Message, true); }
            finally { stopping = false; Sync(); }
        }

        internal void LaunchOriginal()
        {
            try
            {
                string file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "LightCapture", "轻截图.exe");
                Process.Start(new ProcessStartInfo(file) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(file) }).Dispose();
            }
            catch { Report("找不到独立轻截图，请确认 LightCapture 文件夹完整。", true); }
        }

        internal void OpenHelp()
        {
            using (var sheet = new HelpDialog()) sheet.ShowDialog(this);
        }

        private bool waitingInTray, temporaryRequest;
        private Guid temporaryPeer;
        private long idleCloseAt;
        // A released client gets one final status poll. No authority remains.
        private void CloseAfterStatus()
        {
            if (idleCloseAt==0) idleCloseAt=clock.ElapsedMilliseconds+1100;
            else if (clock.ElapsedMilliseconds>=idleCloseAt) Close();
        }
        private string displayedCode;
        private Pane lastAlert;
        private long nextAlertAt;

        private static LabProgram Review(Snapshot s)
        {
            return s==null || !s.Approved || s.Paused || s.Space==null || s.Space.Programs==null ||
                s.PairSeconds<=0 || s.Stopping ? null : s.Space.Programs.Pending;
        }

        private void NotifyRequest(Pane pane,Snapshot pending)
        {
            long at=clock.ElapsedMilliseconds;
            if (at<nextAlertAt || !DesktopNative.DefaultDesktop()) return;
            if (pane.Notice.TrySend(pending,at,EnsureTray,
                delegate(string title,string text) { tray.ShowBalloonTip(6500,title,text,ToolTipIcon.Info); },pane.Owner.Record))
            {
                lastAlert=pane;
                nextAlertAt=at+6500;
            }
        }

        // Each task keeps its own pending notification through pane changes.
        // Never show, restore or activate a window from the timer.
        internal sealed class ApprovalNotice
        {
            private Guid connection;
            internal string Code {get; private set;}
            private int attempts;
            private long retryAt;
            private bool sent;
            internal bool TrySend(Snapshot pending,long at,Action showIcon,Action<string,string> alert,Action<string> record=null)
            {
                var review=Review(pending);
                if (pending==null || pending.Code==null || pending.Approved && review==null || pending.PairSeconds<=0) return false;
                string id=review==null ? pending.Code : review.Id;
                if (Code!=id || connection!=pending.LocalId)
                {
                    Code=id;
                    connection=pending.LocalId;
                    attempts=0;
                    sent=false;
                    retryAt=0;
                }
                if (sent || attempts>=3 || at<retryAt) return false;
                ++attempts;
                retryAt=at+2000*attempts;
                try
                {
                    showIcon();
                    if (review!=null) alert("轻境 · 程序待审","请在工作台核对程序 "+id.Substring(0,8)+" 的源码和输入。批准前不会执行。");
                    else alert(pending.Changing ? "轻境 · 申请追加权限" : "轻境 · 有新的任务申请",
                        "核对码 "+Code+"。请在 "+pending.PairSeconds+" 秒内点击通知，核对目标和权限。");
                    sent=true;
                    return true;
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    if (attempts==1 && record!=null) record("托盘通知未发出，待审期间将重试。");
                    if (attempts==3 && record!=null) record("托盘通知连续三次失败，待审时限不变。");
                    return false;
                }
            }
        }

        internal void WaitForApproval()
        {
            // Create a message loop without ever showing or activating the form.
            var handle = Handle;
            waitingInTray = true;
            temporaryRequest = AppLibrary.Temporary;
            FormClosed += delegate { Application.ExitThread(); };
            timer.Start();
            // The constructor may already have tried a pending notice. Do not
            // bypass its backoff with a second, unconditional icon attempt.
            bool standby = current.Notice.Code==null && (other==null || other.Notice.Code==null);
            RunApprovalLoop(standby && DesktopNative.DefaultDesktop(), EnsureTray, Controller.Record, Application.Run);
        }

        internal static void RunApprovalLoop(bool standbyIcon, Action showIcon, Action<string> record, Action run)
        {
            if (standbyIcon)
            {
                try { showIcon(); }
                catch (System.ComponentModel.Win32Exception)
                {
                    record("暂时无法显示托盘图标，收到申请后将重试通知。");
                }
            }
            // Pending requests use their own notification budget and deadline.
            run();
        }

        private void EnsureTray()
        {
            try { ShowTrayIcon(); }
            catch (System.ComponentModel.Win32Exception)
            {
                // A failed Visible setter can leave an unusable icon marked visible.
                DisposeTray();
                throw;
            }
        }

        private void ShowTrayIcon()
        {
            if (tray == null)
            {
                trayMenu = new ContextMenuStrip();
                trayMenu.Items.Add("显示轻境", null, delegate { ShowManager(); });
                trayPause = new ToolStripMenuItem("暂停助手", null, delegate { TogglePause(); });
                trayStop = new ToolStripMenuItem("立即停止", null, delegate { EndTask(); });
                trayMenu.Items.Add(trayPause);
                trayMenu.Items.Add(trayStop);
                trayMenu.Items.Add(new ToolStripSeparator());
                trayMenu.Items.Add("退出并清理", null, delegate { Close(); });
                tray = new NotifyIcon();
                tray.Icon = logo;
                tray.Text = "轻境";
                tray.ContextMenuStrip = trayMenu;
                tray.DoubleClick += delegate { ShowManager(); };
                tray.BalloonTipClicked += delegate { ShowManager(); };
            }
            tray.Visible = true;
        }

        internal void HideToTray()
        {
            EnsureTray();
            Hide();
            Sync();
        }

        private void ShowManager()
        {
            waitingInTray = false;
            var here=Controller.State();
            var there=other==null ? null : other.Owner.State();
            if (there!=null && there.Code!=null && !there.Approved && CanSwap &&
                (here.Code==null || here.Approved || lastAlert==other && there.Code==other.Notice.Code))
                Swap(there.Space!=null);
            else if (Review(there)!=null && CanSwap && (here.Code==null || here.Approved) &&
                (Review(here)==null || lastAlert==other)) Swap(false);
            here=Controller.State();
            if (here.Code!=null && !here.Approved) tab=here.Space==null ? 0 : 1;
            else if (Review(here)!=null) tab=0;
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            if (tray != null) tray.Visible = false;
            Sync();
            if (tab==0 && Review(Controller.State())!=null) Work.ShowReview();
        }

        internal void SaveText(string label, string text)
        {
            SaveData(this, label, "txt", new UTF8Encoding(false, true).GetBytes(text));
        }

        internal void SaveData(IWin32Window parent, string label, string ext, byte[] data)
        {
            try
            {
                using (var dialog = Saving.Dialog(label + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "." + ext, ext))
                {
                    if (dialog.ShowDialog(parent) != DialogResult.OK) return;
                    Saving.WriteNew(dialog.FileName, ext, data);
                    Controller.Record(ext == "png" ? "本机另存画面" : ext == "txt" ? "本机另存文本" : "本机另存报告 · " + ext.ToUpperInvariant());
                    Report("已另存到 " + dialog.FileName);
                }
            }
            catch (Exception ex) { Report(ex.Message, true); }
        }

        private void DisposeTray()
        {
            var icon = tray;
            var menu = trayMenu;
            tray = null;
            trayMenu = null;
            trayPause = trayStop = null;
            try { if (icon != null) icon.Dispose(); }
            finally { if (menu != null) menu.Dispose(); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                closing = true;
                timer.Dispose();
                DisposeTray();
                if (logo != null) logo.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal static class Saving
    {
        internal static SaveFileDialog Dialog(string name, string ext)
        {
            return new SaveFileDialog { FileName = name, AddExtension = true, DefaultExt = ext, CheckPathExists = true,
                OverwritePrompt = false, RestoreDirectory = true, Filter = (ext == "png" ? "PNG 图片" : ext == "txt" ? "文本文件" : ext.ToUpperInvariant() + " 报告") + " (*." + ext + ")|*." + ext,
                Title = "另存为新文件 · 已有文件不会被覆盖" };
        }

        internal static void WriteNew(string path, string ext, byte[] data)
        {
            if (String.IsNullOrEmpty(path) || !String.Equals(Path.GetExtension(path), "." + ext, StringComparison.OrdinalIgnoreCase) ||
                path.IndexOf(':', 2) >= 0 || !Path.IsPathRooted(path))
                throw new ArgumentException("请选择一个新的 ." + ext + " 文件。");
            try
            {
                using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(data, 0, data.Length);
                    stream.Flush(true);
                }
            }
            catch (IOException) { throw new IOException("未能完整另存，请确认位置可写、空间充足并使用新的文件名。"); }
        }
    }
}
