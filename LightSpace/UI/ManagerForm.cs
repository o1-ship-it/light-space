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
        internal readonly Coordinator Controller;
        private readonly AccessServer server;
        private readonly Rail rail;
        private readonly Home home;
        internal readonly WorkView Work;
        internal readonly AccessView Access;
        private readonly HistoryView history;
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
        private Workspace observed;
        private SpaceKind? retryAsAgent;

        internal ManagerForm(Coordinator owner, AccessServer endpoint)
        {
            Controller = owner;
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
            Work = this.Add(new WorkView(this) { Visible = false });
            Access = this.Add(new AccessView(this) { Visible = false });
            history = this.Add(new HistoryView(this) { Visible = false });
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
            foreach (Control c in new Control[] { home, Work, Access, history }) c.Place(x, top, width, content);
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

        internal void Sync()
        {
            if (closing || IsDisposed || syncing) return;
            syncing = true;
            try
            {
                var s = Controller.State();
                var task = s.Space;
                bool active = task != null, pending = s.Code != null && !s.Approved;
                bool loading = s.Starting || building, ending = s.Stopping || stopping;
                if (observed != task)
                {
                    observed = task;
                    identity.Bind(task);
                    Arrange();
                    Work.Bind(task);
                    Access.Bind(task);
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
                home.Visible = tab == 0 && !active;
                home.Enabled = !loading && !ending && !s.CleanupFailed;
                Work.Visible = tab == 0 && active;
                Access.Visible = tab == 1;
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
                    trayStop.Enabled = stop.Enabled && (active || loading);
                    string next = active ? "轻境 · " + Workspace.Label(task.Kind) + (task.IsAgent ? " · 独立账户" : " · 当前账户") +
                        (pending ? " · 待授权" : s.Paused ? " · 已暂停助手" : "") : "轻境 · 待机";
                    if (tray.Text != next) tray.Text = next;
                }
                string state = active ? (s.Paused ? "已由你接管" : s.Approved ? "已授权助手" : pending ? "等待确认" : "未连接助手") : "待机";
                string total = s.Seconds / 60 + ":" + (s.Seconds % 60).ToString("00");
                heading.Set(tab == 1 ? "连接授权" : tab == 2 ? "操作记录" : active ? Workspace.Label(task.Kind) : "工作台");
                summary.Set(ending ? "正在撤销授权并清理任务进程…" : loading ? "正在创建本次任务…" :
                    active ? (tab == 0 ? "" : Workspace.Label(task.Kind) + "    ·    ") + state + "    ·    任务剩余 " + total +
                        (s.Busy ? "    ·    处理中" : "") :
                    tab == 2 ? "查看本次运行的任务、授权和访问事件" : tab == 1 ? "每个任务单独授权，随时可以收回。" :
                    "Firefox、便笺、文件整理和资料阅读支持独立账户。启动前请核对运行身份。");
                summary.ForeColor = s.Seconds <= 60 && active ? Ui.Amber : Ui.Muted;
                jump.Visible = active || tab != 0;
                jump.Set(tab == 1 ? "返回工作台" : pending ? "核对并授权" : "连接授权");
                string line = "按需启动    ·    当前没有运行中的任务";
                Color color = Ui.Muted;
                if (active) line = task.Kind == SpaceKind.Window ? "共享范围限已选窗口    ·    停止后保留原应用" :
                    "停止任务或任务到期会清空临时内容，请先另存结果。";
                if (active && task.Kind == SpaceKind.Reader) line = task.IsAgent ?
                    "内置阅读器    ·    只显示静态正文，不运行网页脚本" :
                    "独立 Edge 只展示静态内容    ·    退出任务清除临时配置";
                if (active && task.IsLive) line = task.Kind == SpaceKind.Browser ?
                    "全新浏览器配置    ·    网页可运行脚本    ·    连接授权只管理 light_space" :
                    "当前账户的文件权限仍有效    ·    停止时会关闭后台程序";
                if (message != null && clock.ElapsedMilliseconds < messageUntil) { line = message; color = error ? Ui.Red : Ui.Accent; }
                if (pending && tab != 1)
                {
                    line = s.Request == null ? "收到连接请求，请在「连接授权」核对。" :
                        "待授权    " + Coordinator.Describe(s.Request.Requested) + "    ·    " + s.Request.Minutes + " 分钟";
                    color = Ui.Accent;
                }
                if (s.CleanupFailed) { line = "部分任务进程未确认清理。请退出后检查，暂不启动新任务。"; color = Ui.Red; }
                status.Set(line);
                status.ForeColor = color;
                Access.Sync(s, server.Available);
                if (tab == 2) history.Sync(s);
                if (active) Work.Sync(s, tab == 0 && Visible && WindowState != FormWindowState.Minimized && Enabled);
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
            if (kind == SpaceKind.Application || kind == SpaceKind.Browser)
            {
                using (var sheet = new LiveDialog(kind == SpaceKind.Browser))
                    if (sheet.ShowDialog(this) == DialogResult.OK) StartChosen(sheet.Choices);
                return;
            }
            using (var sheet = new TaskDialog(kind))
            {
                if (retryAsAgent == kind) sheet.RetryWithAgent();
                if (sheet.ShowDialog(this) == DialogResult.OK) StartChosen(sheet.Choices);
            }
        }

        private async void StartChosen(Options options) { await BeginTask(options); }

        internal async Task BeginTask(Options options)
        {
            if (building || stopping || closing) return;
            building = true;
            cancelBuild = false;
            message = null;
            Navigate(0);
            try
            {
                await Task.Run(() => Controller.Start(options));
                retryAsAgent = null;
                if (closing || IsDisposed) return;
                if (cancelBuild) await Task.Run(() => Controller.Stop("已取消启动"));
                else
                {
                    Navigate(0);
                    if (options.Kind == SpaceKind.Note && !options.UseAgent && options.Minutes == 3)
                        Report("当前账户体验已启动。点击右下角「连接授权」，试用本机助手。");
                }
            }
            catch (Exception ex)
            {
                if (cancelBuild) return;
                retryAsAgent = options.UseAgent ? (SpaceKind?)options.Kind : null;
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
            Report(snapshot.Paused ? "已恢复助手访问。" : "已暂停助手的新操作，你可以继续在本机处理。");
        }

        internal async void EndTask()
        {
            if (closing || stopping) return;
            if (building) cancelBuild = true;
            stopping = true;
            Sync();
            try
            {
                await Task.Run(() => Controller.Stop("用户已停止任务"));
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

        internal void HideToTray()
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
                tray = new NotifyIcon { Icon = logo, Text = "轻境", ContextMenuStrip = trayMenu };
                tray.DoubleClick += delegate { ShowManager(); };
            }
            tray.Visible = true;
            Hide();
            Sync();
        }

        private void ShowManager()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            if (tray != null) tray.Visible = false;
            Sync();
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
                    Controller.Record(ext == "png" ? "本机另存画面" : "本机另存文本");
                    Report("已另存到 " + dialog.FileName);
                }
            }
            catch (Exception ex) { Report(ex.Message, true); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                closing = true;
                timer.Dispose();
                if (tray != null) tray.Dispose();
                if (trayMenu != null) trayMenu.Dispose();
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
                OverwritePrompt = false, RestoreDirectory = true, Filter = (ext == "png" ? "PNG 图片" : "文本文件") + " (*." + ext + ")|*." + ext,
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
