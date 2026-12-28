using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace LightSpace
{
    internal class Sheet : Form
    {
        protected int W { get { return Ui.L(ClientSize.Width); } }
        protected int H { get { return Ui.L(ClientSize.Height); } }
        protected readonly Label Heading, Hint, Feedback;
        protected readonly ActionButton Apply, Dismiss;

        protected Sheet(string title, string description, string action, int width, int height)
        {
            AutoScaleMode = AutoScaleMode.None;
            Font = Ui.Face(14);
            ForeColor = Ui.Ink;
            BackColor = Color.White;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = MinimizeBox = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ShowInTaskbar = false;
            ShowIcon = false;
            Text = title + "  ·  轻境";
            var screen = Screen.PrimaryScreen.WorkingArea.Size;
            ClientSize = Ui.Size(Math.Min(width, Math.Max(560, Ui.L(screen.Width) - 32)),
                Math.Min(height, Math.Max(410, Ui.L(screen.Height) - 48)));
            Heading = Ui.TextLabel(this, title, 21, true);
            Heading.Place(24, 15, W - 48, 34);
            Hint = Ui.TextLabel(this, description, 13, false, Ui.Muted);
            Hint.Place(24, 49, W - 48, 43);
            Feedback = Ui.TextLabel(this, "", 13, false, Ui.Red);
            Feedback.Place(24, H - 66, W - 290, 56);
            Dismiss = Ui.Button(this, "取消", delegate { DialogResult = DialogResult.Cancel; });
            Dismiss.Place(W - 247, H - 58, 86, 37);
            CancelButton = Dismiss;
            Apply = Ui.Button(this, action, delegate { Commit(); }, Tone.Accent);
            Apply.Place(W - 150, H - 58, 126, 37);
            AcceptButton = Apply;
        }

        protected virtual void Commit() { DialogResult = DialogResult.OK; }
    }

    internal sealed class TaskDialog : Sheet
    {
        internal readonly Options Choices;
        private readonly CheckBox shareControls;
        private Proposal windowRequest;
        private readonly ComboBox duration;
        private readonly bool edit, output;
        private readonly Func<bool> ready;
        private TextBox name, body, path, search;
        private CheckBox samples, allow, proxy, useAgent;
        private Surface execution;
        private Label accountHint, readerHint;
        private bool previousProxy, proxyForAgent;
        private WindowTarget[] targets = new WindowTarget[0];
        private ListBox windows;
        private ActionButton browse, recheck;
        private Label details;
        private readonly int lower;
        private bool listed;

        private static string Intro(SpaceKind kind, bool edit)
        {
            if (edit) return kind == SpaceKind.Note ? "修改会同步到后台便笺。任务结束前，可以将内容另存为文本。"
                : "先创建待审阅结果。请用 .txt 或 .md 文件名，最多 256 KiB。任务结束前记得手动另存。";
            switch (kind)
            {
                case SpaceKind.Note: return "在后台桌面打开便笺。可先用示例，或输入你自己的标题和正文。";
                case SpaceKind.Files: return "只导入所选文件夹顶层的 UTF-8 文本快照，支持 .txt 和 .md。\r\n每份最多 256 KiB，最多 64 份、共 4 MiB。";
                case SpaceKind.Reader: return "留空可离线试读两篇文章。在线阅读只请求你列出的公开网址，请勿填写私密链接。";
                default: return "只共享一扇已有窗口，使用当前账户。可用进程、位置和编号区分重名窗口。前台程序暂停控件操作。";
            }
        }

        internal TaskDialog(SpaceKind kind, Workspace active = null)
            : this(kind, active, () => AgentIdentity.IsReady,
                active == null && kind != SpaceKind.Window && File.Exists(AgentIdentity.Receipt)) { }

        internal TaskDialog(SpaceKind kind, Workspace active, Func<bool> identityReady, bool preselectAgent = false)
            : base(active == null ? Workspace.Label(kind) : kind == SpaceKind.Note ? "编辑便笺" : "新建结果",
                Intro(kind, active != null), active == null ? "启动任务" : kind == SpaceKind.Note ? "更新便笺" : "创建结果",
                kind == SpaceKind.Window ? 728 : 624, active == null ? 506 : 458)
        {
            edit = active != null;
            output = edit && kind == SpaceKind.Files;
            ready = identityReady;
            Choices = new Options { Kind = kind };
            lower = H - (edit ? 80 : kind == SpaceKind.Window ? 133 : 141);
            if (edit)
            {
                var badge = this.Add(new ExecutionBadge());
                badge.Bind(active);
                Heading.Place(24, 15, W - 64 - badge.LogicalWidth, 34);
                badge.Place(W - 24 - badge.LogicalWidth, 17, badge.LogicalWidth, 30);
            }
            else if (kind == SpaceKind.Window)
            {
                AcceptButton=null;
                Ui.TextLabel(this, "任务时长", 14, true).Place(24, H - 117, 80, 30);
                duration = DurationChoice(this);
                duration.Place(108, H - 116, 114, 30);
                shareControls=Ui.Check(this,"允许申请读取和操作控件（可能修改真实内容）");
                shareControls.Place(238,H-118,W-262,32);
            }
            else
            {
                execution = this.Add(new Surface { Radius = 10 });
                execution.Place(24, H - 131, W - 48, 68);
                Ui.TextLabel(execution, "任务时长", 14, true).Place(14, 7, 80, 28);
                duration = DurationChoice(execution);
                duration.Place(98, 8, 108, 28);
                useAgent = Ui.Check(execution, "使用独立账户 LightSpaceAgent");
                useAgent.Place(222, 6, W - 284, 28);
                accountHint = Ui.TextLabel(execution, "", 13);
                accountHint.AccessibleName = "执行账户状态";
                recheck = Ui.Button(execution, "重新检查", delegate { UpdateIdentity(); }, Tone.Normal);
                recheck.Place(W - 145, 35, 84, 27);
                useAgent.CheckedChanged += delegate { UpdateIdentity(); };
                Feedback.Place(24, H - 59, W - 280, 41);
                Feedback.ForeColor = Ui.Muted;
                Feedback.Text = "任务结束时清空未另存的内容。";
            }
            if (kind == SpaceKind.Note || output)
            {
                Ui.TextLabel(this, output ? "文件名" : "标题", 14, true).Place(24, 103, 70, 29);
                name = Ui.Input(this);
                name.AccessibleName = output ? "文件名" : "标题";
                name.MaxLength = output ? 255 : 80;
                name.Text = output ? "整理结果.md" : edit ? active.Title : Choices.NoteTitle;
                name.Place(95, 103, W - 119, 29);
                Ui.TextLabel(this, output ? "正文" : "正文    ·    最多 2,000 字", 14, true).Place(24, 142, W - 48, 27);
                body = Ui.Input(this, true);
                body.AccessibleName = "正文";
                body.MaxLength = output ? 262144 : 2000;
                body.Text = output ? "" : edit ? active.Body : Choices.NoteBody;
                body.Place(24, 174, W - 48, lower - 174);
                ActiveControl = name;
            }
            else if (kind == SpaceKind.Files)
            {
                samples = Ui.Check(this, "使用两份内置示例文件", true);
                samples.Place(24, 100, W - 48, 30);
                path = Ui.Input(this, false, true);
                path.Text = "示例    /    项目计划.md  和  会议记录.txt";
                path.Place(24, 141, W - 172, 30);
                path.AccessibleName = "输入来源";
                browse = Ui.Button(this, "选择文件夹", Browse, Tone.Normal, Glyph.Folder);
                browse.Place(W - 138, 138, 114, 36);
                samples.CheckedChanged += delegate
                {
                    if (samples.Checked) { path.Text = "示例    /    项目计划.md  和  会议记录.txt"; Choices.Folder = null; }
                    else if (Choices.Folder == null) path.Text = "";
                };
                allow = Ui.Check(this, "允许在临时结果区新建文本", false);
                allow.Place(24, 195, W - 48, 30);
                Ui.TextLabel(this, "原文件保持只读。新结果由你审阅并逐份另存。\r\n启动后，仍需单独批准助手读取或写入。", 13, false,
                    Ui.Muted).Place(43, 227, W - 67, Math.Min(61, lower - 227));
                if (lower >= 355)
                    Ui.TextLabel(this, "建议先用示例，或选一个仅含可共享资料的新文件夹。", 13, false, Ui.Accent).Place(24, lower - 34, W - 48, 30);
            }
            else if (kind == SpaceKind.Reader)
            {
                Ui.TextLabel(this, "公开 HTTPS 地址    ·    每行一个，最多八个", 14, true).Place(24, 101, W - 48, 28);
                body = Ui.Input(this, true);
                body.MaxLength = 16400;
                body.AccessibleName = "公开 HTTPS 文章地址";
                body.Place(24, 134, W - 48, lower - 220);
                proxy = Ui.Check(this, "");
                proxy.Place(24, lower - 82, W - 48, 29);
                readerHint = Ui.TextLabel(this, "", 13, false, Ui.Muted);
                readerHint.Place(24, lower - 51, W - 48, 49);
                ActiveControl = body;
            }
            else
            {
                Ui.TextLabel(this, "查找", 14, true).Place(24, 103, 46, 29);
                search = Ui.Input(this);
                search.AccessibleName = "按进程或标题筛选";
                search.Place(73, 103, W - 218, 29);
                search.TextChanged += delegate { Filter(); };
                Ui.Button(this, "刷新列表", delegate { ListTargets(); }, Tone.Normal, Glyph.Refresh).Place(W - 134, 99, 110, 35);
                windows = this.Add(new ListBox { Font = Ui.Face(14), IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle,
                    ForeColor = Ui.Ink, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = Ui.U(47), AccessibleName = "本机可选窗口" });
                windows.Place(24, 144, W - 48, lower - 180);
                windows.DrawItem += DrawWindow;
                windows.SelectedIndexChanged += delegate { Apply.Enabled = windows.SelectedItem != null; };
                details = Ui.TextLabel(this, "", 13, false, Ui.Muted);
                details.Place(24, lower - 34, W - 48, 32);
                ActiveControl = search;
                Apply.Enabled = false;
                // Opening this chooser is the only human action that enumerates local window titles.
                Shown += delegate { if (!listed) ListTargets(); };
            }
            if (useAgent != null)
            {
                // A binding selects the safer default. Even a stale binding stays selected
                // until the person explicitly opts out or resolves the failed check.
                if (preselectAgent) useAgent.Checked = true;
                else UpdateIdentity();
            }
        }

        internal void ConfirmShare(Proposal request,string code)
        {
            if(Choices.Kind!=SpaceKind.Window || request==null || request.Mode!="window") throw new InvalidOperationException();
            windowRequest=request;
            duration.Items.Clear();
            duration.Items.Add(request.Minutes+" 分钟");
            duration.SelectedIndex=0;
            duration.Enabled=false;
            Heading.Text="共享已打开的窗口    ·    "+code;
            Hint.Text="当前账户  ·  "+Coordinator.Describe(request.Requested)+"  ·  "+request.Minutes+" 分钟"+
                ((request.Requested & Rights.View)==0 ? "" : request.Single ? "  ·  一张图" : "  ·  多次取图")+
                "\r\n仅共享选定窗口。操作可能更改真实内容，程序在前台时不操作控件。";
            Apply.Set("批准共享");
            AcceptButton=null;
            shareControls.Enabled=(request.Requested & Rights.Read)!=0;
        }

        internal void RetryWithAgent()
        {
            if (useAgent != null) useAgent.Checked = true;
        }

        private static ComboBox DurationChoice(Control parent)
        {
            var choice = Ui.Combo(parent, "5 分钟", "15 分钟", "30 分钟", "60 分钟");
            choice.AccessibleName = "任务时长";
            choice.SelectedIndex = 1;
            return choice;
        }

        // This check only informs the form. The launcher must verify the actual worker identity.
        private bool UpdateIdentity()
        {
            bool independent = useAgent.Checked;
            if (Choices.Kind == SpaceKind.Note)
                Hint.Set(independent ? "便笺在独立账户的后台桌面运行。预览和授权画面只取自便笺画布，不读取电脑屏幕。" :
                    Intro(SpaceKind.Note, false));
            if (proxy != null)
            {
                if (independent != proxyForAgent)
                {
                    if (independent) previousProxy = proxy.Checked;
                    // Never carry an opt-in from one execution identity to another.
                    proxy.Checked = !independent && previousProxy;
                    proxyForAgent = independent;
                }
                proxy.Text = independent ? "仅本次允许独立账户使用本机代理（系统或 HTTPS_PROXY）" :
                    "仅本次使用本机代理（系统或 HTTPS_PROXY）";
                readerHint.Set(independent ?
                    "内置阅读器只提取静态正文，不执行脚本。默认直连。\r\n仅在信任本机代理时勾选。代理负责最终连接，轻境不提供登录凭据。" :
                    "用独立 Edge 显示静态正文。使用代理时，最终解析与连接由代理完成。\r\n仅支持无需登录或跳转的页面。提取的文字可能不完整。");
            }
            bool available = !independent;
            if (independent)
            {
                try { available = ready(); }
                catch { available = false; }
            }
            Apply.Enabled = available;
            recheck.Visible = !available;
            accountHint.Place(14, 36, W - (available ? 76 : 164), 25);
            execution.Fill = !available ? Ui.Tints[1] : independent ? Ui.Soft : Ui.Paper;
            accountHint.ForeColor = !available ? Ui.Amber : independent ? Ui.Deep : Ui.Muted;
            accountHint.Set(!available ? "未就绪。首次设置请手动打开同目录的「轻境账户.exe」。" :
                independent ? "启动时核验独立标准账户。若核验失败，任务不会启动。" :
                Choices.Kind == SpaceKind.Files ? "使用当前账户。文件执行器另受限于本次任务的权限。" :
                "使用当前账户。后台桌面与当前窗口分开，文件权限仍属于你的账户。");
            execution.Invalidate(true);
            return available;
        }

        private void ListTargets()
        {
            listed = true;
            try { targets = WindowLease.Candidates(); Feedback.Text = ""; }
            catch (Exception ex) { targets = new WindowTarget[0]; Feedback.Text = ex.Message; }
            Filter();
        }

        private void Filter()
        {
            windows.BeginUpdate();
            windows.Items.Clear();
            string value = search.Text.Trim();
            foreach (var target in targets)
                if (target.ToString().IndexOf(value, StringComparison.CurrentCultureIgnoreCase) >= 0) windows.Items.Add(target);
            windows.EndUpdate();
            windows.SelectedIndex = -1;
            Apply.Enabled = false;
            details.Text = windows.Items.Count == 0 ? "没有可选窗口。请检查目标是否已经还原，再刷新列表。" :
                "可选 " + windows.Items.Count + " 个窗口    ·    选择有效期 2 分钟    ·    列表只在本机显示";
        }

        private void DrawWindow(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= windows.Items.Count) return;
            var t = (WindowTarget)windows.Items[e.Index];
            bool selected = (e.State & DrawItemState.Selected) != 0;
            var r = e.Bounds;
            using (var b = new SolidBrush(selected ? Ui.Soft : Color.White)) e.Graphics.FillRectangle(b, r);
            Ui.Draw(e.Graphics, t.Title, 14, true, selected ? Ui.Deep : Ui.Ink,
                new Rectangle(r.Left + Ui.U(10), r.Top + Ui.U(2), r.Width - Ui.U(20), Ui.U(23)));
            Ui.Draw(e.Graphics, t.Description, 12, false, Ui.Muted,
                new Rectangle(r.Left + Ui.U(10), r.Top + Ui.U(24), r.Width - Ui.U(20), Ui.U(20)));
            if (selected) e.DrawFocusRectangle();
        }

        private void Browse(object sender, EventArgs e)
        {
            using (var dialog = new FolderBrowserDialog { Description = "只选准备共享的文本文件夹", ShowNewFolderButton = false })
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    Choices.Folder = dialog.SelectedPath;
                    samples.Checked = false;
                    path.Text = Choices.Folder;
                    path.SelectionStart = path.Text.Length;
                    path.ScrollToCaret();
                }
        }

        protected override void Commit()
        {
            try
            {
                if (useAgent != null)
                {
                    Choices.UseAgent = useAgent.Checked;
                    if (!UpdateIdentity()) return;
                }
                if (!edit) Choices.Minutes = windowRequest!=null ? windowRequest.Minutes : new[] { 5, 15, 30, 60 }[duration.SelectedIndex];
                if (Choices.Kind == SpaceKind.Note || output)
                {
                    Choices.NoteTitle = name.Text.Trim();
                    Choices.NoteBody = body.Text;
                    if (Choices.NoteTitle.Length == 0) throw new ArgumentException(output ? "请填写文件名。" : "请填写标题。");
                    if (output) AuthorizedFolder.ValidateName(Choices.NoteTitle);
                    else DesktopNative.ValidateNote(Choices.NoteTitle, Choices.NoteBody);
                }
                else if (Choices.Kind == SpaceKind.Files)
                {
                    Choices.SampleFiles = samples.Checked;
                    Choices.AllowOutputs = allow.Checked;
                    if (!samples.Checked && String.IsNullOrEmpty(Choices.Folder)) throw new ArgumentException("请选择文件夹或勾选内置示例。");
                }
                else if (Choices.Kind == SpaceKind.Reader)
                {
                    Choices.Pages = body.Lines.Select(s => s.Trim()).Where(s => s != "").ToArray();
                    Choices.UseLocalProxy = !Choices.UseAgent && Choices.Pages.Length != 0 && proxy.Checked;
                    Choices.ShareLocalProxy = Choices.UseAgent && Choices.Pages.Length != 0 && proxy.Checked;
                    if (Choices.Pages.Length > 8) throw new ArgumentException("每次最多打开八份资料。");
                    foreach (string s in Choices.Pages) BrowserTask.Validate(s);
                }
                else
                {
                    Choices.Target = windows.SelectedItem as WindowTarget;
                    if (Choices.Target == null) throw new ArgumentException("请选择一个窗口。");
                    Choices.Target.CheckFreshSelection();
                    Choices.AllowWindowControls=shareControls.Checked;
                    if(windowRequest!=null && (windowRequest.Requested & Rights.Read)!=0 && !Choices.AllowWindowControls)
                        throw new ArgumentException("申请包含控件。请核对后勾选，或取消本次共享。");
                }
                base.Commit();
            }
            catch (Exception ex) { Feedback.ForeColor = Ui.Red; Feedback.Text = ex.Message; }
        }
    }
}
