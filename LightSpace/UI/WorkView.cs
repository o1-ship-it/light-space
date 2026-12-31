using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LightSpace
{
    internal sealed class Canvas : Control
    {
        private Bitmap image;
        private string prompt;
        internal Canvas()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            AccessibleName = "任务画面预览";
            BackColor = Ui.Hex(0xe6ecef);
        }

        internal void UpdateImage(byte[] bytes, string text)
        {
            if (image != null) { image.Dispose(); image = null; }
            prompt = text;
            if (bytes != null)
            {
                using (var stream = new MemoryStream(bytes, false))
                using (var bitmap = new Bitmap(stream)) image = new Bitmap(bitmap);
            }
            Invalidate();
        }

        internal Rectangle ImageBounds()
        {
            if (image==null) return Rectangle.Empty;
            int inset = Ui.U(8);
            double ratio = Math.Min(1.0, Math.Min((Width - 2.0 * inset) / image.Width, (Height - 2.0 * inset) / image.Height));
            int w = (int)Math.Round(image.Width * ratio), h = (int)Math.Round(image.Height * ratio);
            return new Rectangle((Width-w)/2,(Height-h)/2,w,h);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (image == null)
            {
                Ui.Draw(e.Graphics, prompt ?? "正在准备画面…", 14, false, Ui.Muted, Rectangle.Inflate(ClientRectangle, -12, -2), TextFormatFlags.HorizontalCenter);
                return;
            }
            var dest=ImageBounds();
            if (dest.Width<=0 || dest.Height<=0) return;
            if (dest.Size==image.Size) e.Graphics.DrawImageUnscaled(image, dest.Location);
            else
            {
                e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                e.Graphics.DrawImage(image, dest, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && image != null) { image.Dispose(); image = null; }
            base.Dispose(disposing);
        }
    }

    internal sealed class WorkView : Surface
    {
        private readonly ManagerForm host;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Label title, detail, meta, page, progressLabel;
        private readonly ActionButton verify, refresh, save, edit, keep, prev, next, interact, startPage, appWindow, appCheck, point, overview, keyboard, commands;
        private readonly CheckBox watch;
        private readonly ComboBox progress;
        private readonly FilesView files;
        internal readonly LabView Lab;
        private readonly ActionButton review;
        private readonly ProjectReviewView project;
        private readonly Canvas picture;
        private FrameViewer viewer;
        private Workspace task;
        private Frame displayed;
        private string problem;
        private long due;
        private int requested;
        private int observedRevision;
        private long autoDue;
        private bool local, selecting;

        internal WorkView(ManagerForm manager)
        {
            host = manager;
            Fill = Color.White;
            Stroke = Ui.Border;
            title = Ui.TextLabel(this, "", 16, true);
            detail = Ui.TextLabel(this, "", 13, false, Ui.Muted);
            refresh = Ui.Button(this, "刷新", delegate { Take(); }, Tone.Normal, Glyph.Refresh);
            verify = Ui.Button(this,"本人验证",delegate { VerifyLocally(); },Tone.Tint);
            verify.Visible=false;
            save = Ui.Button(this, "保存图片", delegate { SavePreview(); }, Tone.Accent, Glyph.Save);
            watch = Ui.Check(this, "每 2 秒观察");
            watch.CheckedChanged += delegate
            {
                due = clock.ElapsedMilliseconds + 2000;
                if (task != null && (task.Kind == SpaceKind.Window || task.IsLive)) host.Controller.Record(watch.Checked ? "开始本机定时观察" : "关闭本机定时观察");
            };
            picture = this.Add(new Canvas());
            picture.Click += delegate { Enlarge(); };
            meta = Ui.TextLabel(this, "", 13, false, Ui.Muted);
            edit = Ui.Button(this, "编辑便笺", delegate { EditNote(); }, Tone.Tint, Glyph.Edit);
            interact = Ui.Button(this, "操作控件", delegate { Inspect(); }, Tone.Tint, Glyph.Edit);
            appWindow = Ui.Button(this,"切换窗口",delegate { SelectAppWindow(); },Tone.Normal);
            appCheck = Ui.Button(this,"兼容检查",delegate { CheckApplication(); },Tone.Normal);
            overview=Ui.Button(this,"窗口总览",delegate { Overview(); },Tone.Normal);
            commands=Ui.Button(this,"菜单",delegate { Commands(); },Tone.Normal);
            keyboard=Ui.Button(this,"按键",delegate { Keyboard(); },Tone.Normal);
            point = Ui.Button(this,"画面操作",delegate { SelectPoint(); },Tone.Normal);
            startPage = Ui.Button(this, "回起始页", delegate { Switch(0); });
            startPage.AccessibleDescription = "暂停已连接的助手，重新打开本次选定的起始页，页面未提交的内容可能丢失。";
            keep = Ui.Button(this, "另存文本", delegate { if (task!=null && task.CodeEditor) Inspect(true); else if (task!=null) host.SaveText("便笺", task.Title + "\r\n\r\n" + task.Body); }, Tone.Normal, Glyph.Save);
            prev = Ui.Button(this, "", delegate { Switch(-1); }, Tone.Normal, Glyph.Back);
            next = Ui.Button(this, "", delegate { Switch(1); }, Tone.Normal, Glyph.Next);
            prev.AccessibleName = "上一个";
            next.AccessibleName = "下一个";
            page = Ui.TextLabel(this, "", 14, true);
            page.TextAlign = ContentAlignment.MiddleCenter;
            progressLabel = Ui.TextLabel(this, "阅读位置", 14, false, Ui.Muted);
            progress = Ui.Combo(this, "顶部", "10%", "20%", "30%", "40%", "50%", "60%", "70%", "80%", "90%", "底部");
            progress.AccessibleName = "阅读位置";
            progress.SelectionChangeCommitted += delegate
            {
                int value = progress.SelectedIndex * 10;
                if (selecting || task == null) return;
                if (task.IsLive) host.Controller.PauseIfConnected(task);
                Change(x => x.Scroll(value), "本机调整阅读位置");
            };
            files = this.Add(new FilesView(host));
            Lab = this.Add(new LabView(host) { Visible = false });
            project = this.Add(new ProjectReviewView(host));
            review = Ui.Button(this,"审核程序",delegate { project.Open(); },Tone.Tint);
            review.Visible=false;
            Resize += delegate { Arrange(); };
        }

        internal bool Working { get { return local; } }
        internal void HideViewer()
        {
            if (viewer != null && !viewer.IsDisposed) viewer.Close();
        }

        internal void Bind(Workspace value)
        {
            task = value;
            if (viewer != null && !viewer.IsDisposed) viewer.Close();
            watch.Checked = false;
            local = false;
            problem = null;
            requested = -1;
            observedRevision = 0;
            autoDue = 0;
            displayed = null;
            picture.UpdateImage(null, null);
            files.Bind(value != null && value.Kind == SpaceKind.Files ? value : null);
            Lab.Bind(value != null && value.Lab != null ? value : null);
            project.Bind(value != null && value.PythonProject ? value : null);
            review.Visible=value != null && value.PythonProject;
            title.Visible = detail.Visible = value == null || value.Lab == null;
            if (value == null) { title.Text = detail.Text = meta.Text = page.Text = ""; return; }
            title.Text = value.Scope;
            detail.Text = value.IsAgent && value.Kind == SpaceKind.Note ?
                "画面只来自便笺画布，不读取其他窗口。" : value.Description;
            detail.ForeColor = Ui.Muted;
            bool note = value.Kind == SpaceKind.Note, reader = value.Kind == SpaceKind.Reader, window = value.Kind == SpaceKind.Window;
            picture.Visible = meta.Visible = refresh.Visible = save.Visible = value.Kind != SpaceKind.Files && value.Lab == null;
            files.Visible = value.Kind == SpaceKind.Files;
            edit.Visible = note;
            keep.Visible = note || value.CodeEditor;
            interact.Visible = value.IsLive;
            interact.Set((value.Available & Rights.Interact) != 0 ? "操作控件" : "读取控件");
            overview.Visible = appCheck.Visible = appWindow.Visible = value.Kind == SpaceKind.Application && !value.CodeEditor;
            commands.Visible=(value.Available & Rights.Menu)!=0;
            keyboard.Visible=(value.Available & Rights.Keyboard)!=0;
            point.Visible = (value.Available & Rights.Pointer) != 0;
            startPage.Visible = value.Kind == SpaceKind.Browser;
            verify.Visible = value.LocalBrowser!=null && value.LocalBrowser.LocalVerification;
            watch.Visible = window || value.IsLive;
            page.Visible = prev.Visible = next.Visible = note || reader || value.Kind == SpaceKind.Browser && value.PageCount > 1;
            progressLabel.Visible = reader;
            progress.Visible = reader || value.Kind == SpaceKind.Browser;
            Arrange();
        }

        private void Arrange()
        {
            int w = Ui.L(Width), h = Ui.L(Height);
            bool window = task != null && task.Kind == SpaceKind.Window;
            int gap = w < 670 ? 13 : 20;
            int side = task != null && task.Kind == SpaceKind.Files ? 2 * gap : 216 + gap * 2;
            if (task!=null && task.Kind==SpaceKind.Application) side+=101;
            title.Place(gap, 10, w - side, 27);
            detail.Place(gap, 37, w - side, 23);
            appCheck.Place(w-gap-309,17,92,36);
            verify.Place(w-gap-309,17,92,36);
            if (task!=null && task.LocalBrowser!=null && task.LocalBrowser.LocalVerification)
            {
                title.Place(gap,10,w-side-101,27);
                detail.Place(gap,37,w-side-101,23);
            }
            refresh.Place(w - gap - 208, 17, 87, 36);
            save.Place(w - gap - 112, 17, 112, 36);
            Lab.Place(gap, 12, w - 2 * gap, h - 24);
            project.Place(gap,12,w - 2 * gap,h - 24);
            review.Place(gap+238,h-53,114,36);
            files.Place(gap, 74, w - gap * 2, h - 74 - gap);
            int bottom = window ? 60 : 94;
            picture.Place(gap, 70, w - gap * 2, h - 70 - bottom);
            meta.Place(gap, h - bottom + (window ? 9 : 4), w - 2 * gap - (window ? 136 : 0), window ? 36 : 27);
            watch.Place(w - gap - 121, h - 51, 121, 36);
            interact.Place(gap, h - 53, 116, 36);
            edit.Place(gap, h - 53, 112, 36);
            keep.Place(gap + 120, h - 53, 110, 36);
            progressLabel.Place(gap, h - 53, 74, 36);
            progress.Place(gap + 78, h - 49, 103, 30);
            prev.Place(w - gap - 193, h - 53, 39, 36);
            page.Place(w - gap - 154, h - 53, 115, 36);
            next.Place(w - gap - 39, h - 53, 39, 36);
            if (task != null && task.IsLive)
            {
                watch.Place(gap + 128, h - 53, 122, 36);
                progress.Place(gap + 254, h - 49, 87, 30);
                startPage.Place(gap + 352, h - 53, 100, 36);
                if (task.Kind == SpaceKind.Application)
                {
                    bool small=w<670;
                    int cell=small ? 76 : w<730 ? 83 : 96;
                    int at=gap, pad=small ? 5 : 7, mini=small ? 51 : 60;
                    interact.Symbol=small ? Glyph.None : Glyph.Edit;
                    interact.Place(at,h-53,small ? 88 : 104,36); at+=(small ? 88 : 104)+pad;
                    appWindow.Place(at,h-53,cell,36); at+=cell+pad;
                    overview.Place(at,h-53,cell,36); at+=cell+pad;
                    point.Place(at,h-53,cell,36);
                    if ((task.Available & Rights.Pointer)!=0) at+=cell+pad;
                    keyboard.Place(at,h-53,mini,36); at+=mini+pad;
                    commands.Place(at,h-53,mini,36);
                    watch.Place(w-gap-110,h-53,110,36);
                }
                if (w < 700 && task.Kind == SpaceKind.Browser && task.PageCount > 1)
                {
                    interact.Place(gap, h - 53, 108, 36);
                    watch.Place(gap + 116, h - 53, 112, 36);
                    progress.Place(gap + 230, h - 49, 76, 30);
                    startPage.Place(gap + 314, h - 53, 92, 36);
                    prev.Place(w - gap - 143, h - 53, 39, 36);
                    page.Place(w - gap - 104, h - 53, 65, 36);
                }
            }
        }

        internal void Sync(Snapshot s, bool onScreen)
        {
            var t = task;
            if (t == null) return;
            if (t.Lab != null) { Lab.Sync(s); return; }
            if (t.Kind == SpaceKind.Files) { files.Sync(s, onScreen); return; }
            bool can = !local && !s.Busy && !s.Stopping && t.Valid;
            commands.Enabled = keyboard.Enabled = overview.Enabled = appCheck.Enabled = appWindow.Enabled = point.Enabled = edit.Enabled = keep.Enabled = watch.Enabled = refresh.Enabled = progress.Enabled = interact.Enabled = startPage.Enabled = can;
            if (t.PythonProject)
            {
                project.Sync(s);
                bool pending = t.Programs.Pending!=null;
                bool executing = host.Controller.RunningProgram(t);
                review.Set(pending ? "审核程序" : executing ? "查看运行" : "运行结果");
                review.Style = pending ? Tone.Accent : Tone.Tint;
                review.Enabled = !s.Stopping && !local && (pending || executing || t.LastProject!=null);
                if (pending) keep.Enabled = interact.Enabled = false;
            }
            verify.Enabled = can;
            prev.Enabled = can && t.Page > 1;
            next.Enabled = can && t.Page < t.PageCount;
            page.Set((t.Kind == SpaceKind.Reader ? "文章 " : t.Kind == SpaceKind.Browser ?
                (Ui.L(Width) < 700 ? "" : "站点 ") : "页码 ") + t.Page + " / " + t.PageCount);
            if ((t.Kind == SpaceKind.Reader || t.Kind == SpaceKind.Browser) && !progress.DroppedDown)
            {
                progress.Enabled = can && t.Scrollable;
                progressLabel.Set(t.Scrollable ? "阅读位置" : "全文一屏");
                selecting = true;
                progress.SelectedIndex = Math.Max(0, Math.Min(10, (t.Position + 5) / 10));
                selecting = false;
                detail.Set(t.Description + (t.Truncated ? "    ·    部分内容已截断" : ""));
                detail.ForeColor = t.Truncated ? Ui.Amber : Ui.Muted;
            }
            var frame = t.Valid ? t.LastFrame : null;
            if (frame != displayed && (frame != null || !s.Busy || !t.Valid))
            {
                displayed = frame;
                if (frame != null) problem = null;
                picture.UpdateImage(frame == null ? null : frame.Png, problem);
            }
            if (!t.Valid && watch.Checked) watch.Checked = false;
            if (viewer != null && !viewer.IsDisposed && t.IsLive)
                viewer.Sync(displayed, watch.Checked, onScreen, s.Paused, s.Stopping || !t.Valid);
            save.Enabled = displayed != null && t.Valid;
            var cursor = save.Enabled ? Cursors.Hand : Cursors.Default;
            if (picture.Cursor != cursor) picture.Cursor = cursor;
            meta.ForeColor = problem != null ? Ui.Red : Ui.Muted;
            string gap = Ui.L(meta.Width) < 610 ? "  ·  " : "    ·    ";
            bool onDemand=t.IsLive || t.Kind==SpaceKind.Window;
            meta.Set(problem ?? (displayed == null ? (s.Busy ? "正在处理…" :
                onDemand ? "按需取图。点击「刷新」查看当前画面。" : "暂无可保存的画面") :
                displayed.Source + gap + displayed.Quality + gap + displayed.Width + " × " + displayed.Height +
                gap + displayed.At.ToLocalTime().ToString("HH:mm:ss") + gap + "点击画面放大"));
            if (!can || !onScreen || project.Visible) return;
            // Allow a rapid sequence of MCP inspections and actions to finish before
            // competing with it for a local preview. Only the newest revision matters.
            if (t.IsLive && observedRevision != t.Revision)
            {
                observedRevision = t.Revision;
                autoDue = clock.ElapsedMilliseconds + 480;
            }
            if (ShouldRefresh(onDemand,s.Paused,watch.Checked,
                frame==null && requested!=t.Revision && clock.ElapsedMilliseconds>=autoDue,
                clock.ElapsedMilliseconds>=Math.Max(autoDue,due))) Take(true);
        }

        // A task revision or newly opened management window is not a
        // request for pixels. Only a local decision can enable observation.
        internal static bool ShouldRefresh(bool onDemand,bool paused,bool watch,bool changed,bool due)
        {
            return !paused && (onDemand ? watch && due : changed);
        }

        internal void Enlarge()
        {
            if (task == null || displayed == null || !task.Valid) return;
            if (viewer != null && !viewer.IsDisposed) viewer.Close();
            var origin = task;
            Action<bool> follow = null;
            if (origin.IsLive)
                follow = delegate(bool enabled)
                {
                    if (task != origin || !origin.Valid || IsDisposed) return;
                    watch.Checked = enabled;
                    host.Sync();
                };
            viewer = new FrameViewer(host, displayed, origin.IsAgent, follow);
            viewer.Show(host);
            host.Sync();
        }

        private void SavePreview()
        {
            var frame = displayed;
            if (frame == null || task == null || !task.Valid) return;
            host.SaveData(host, "轻境画面", "png", frame.Png);
        }

        private async void CheckApplication()
        {
            var t=task;
            if (t==null || t.Kind!=SpaceKind.Application || local) return;
            host.Controller.PauseIfConnected(t);
            local=true;
            host.Sync();
            try
            {
                ApplicationCheck report=null;
                await Task.Run(()=>host.Controller.Local(t,x=>report=ApplicationCheck.Measure(x),"本机检查应用兼容性"));
                if (IsDisposed || task!=t || report==null || !t.Valid) return;
                problem=report.ImageError;
                if (problem!=null)
                {
                    watch.Checked=false;
                    displayed=null;
                    picture.UpdateImage(null,"当前窗口无法预览，可读取控件或切换窗口。");
                }
                host.Sync();
                using(var sheet=new AppCheckDialog(report,t.IsAgent)) sheet.ShowDialog(host);
            }
            catch(Exception ex){if (!IsDisposed && task==t) host.Report(ex.Message,true);}
            finally { if(!IsDisposed && task==t) {local=false;host.Sync();} }
        }

        private async void SelectAppWindow()
        {
            var t=task;
            if (t==null || t.Kind!=SpaceKind.Application || local) return;
            host.Controller.PauseIfConnected(t);
            local=true;
            host.Sync();
            try
            {
                System.Collections.Generic.Dictionary<string,object>[] list=null;
                await Task.Run(()=>host.Controller.Local(t,x=>list=x.AppWindows(),"本机读取应用窗口清单"));
                if (IsDisposed || task!=t) return;
                using(var sheet=new AppWindowDialog(list))
                {
                    if (sheet.ShowDialog(host)!=DialogResult.OK || task!=t || !t.Valid) return;
                    await Task.Run(()=>host.Controller.Local(t,x=>x.SelectAppWindow(sheet.Selection),"本机切换观察窗口"));
                    if (!IsDisposed && task==t) {problem=null;host.Report("已切换观察窗口，控件和画面需重新获取。");}
                }
            }
            catch(Exception ex){if (!IsDisposed && task==t) host.Report(ex.Message,true);}
            finally { if(!IsDisposed && task==t) {local=false;host.Sync();} }
        }

        private async void Overview()
        {
            var t=task;
            if (t==null || t.Kind!=SpaceKind.Application || local) return;
            var owner=host.Controller;
            owner.PauseIfConnected(t);
            local=true;
            host.Sync();
            try
            {
                string layout="tiles";
                int offset=0;
                while (!IsDisposed && task==t && t.Valid)
                {
                    AppOverview data=null;
                    await Task.Run(()=>owner.Local(t,x=>data=x.Overview(layout,offset),
                        layout=="desktop" ? "本机查看任务全景" : "本机查看应用窗口总览"));
                    if (IsDisposed || task!=t) return;
                    using(var sheet=new OverviewDialog(data))
                    {
                        var result=sheet.ShowDialog(host);
                        if (task!=t || !t.Valid) return;
                        if (result==DialogResult.Retry) { layout=sheet.LayoutMode; offset=sheet.Offset; continue; }
                        if (result!=DialogResult.OK) return;
                        await Task.Run(()=>owner.Local(t,x=>x.SelectAppWindow(sheet.Selection),"本机从总览切换窗口"));
                        if (!IsDisposed && task==t) { problem=null; host.Report("已切换观察窗口，请核对最新画面。"); }
                        return;
                    }
                }
            }
            catch(Exception ex){if(!IsDisposed && task==t) host.Report(ex.Message,true);}
            finally {if(!IsDisposed && task==t){local=false;host.Sync();}}
        }

        private async void Commands()
        {
            var t=task;
            if(t==null || (t.Available & Rights.Menu)==0 || local) return;
            var owner=host.Controller;
            owner.PauseIfConnected(t);
            local=true;
            host.Sync();
            try
            {
                System.Collections.Generic.Dictionary<string,object>[] list=null;
                await Task.Run(()=>owner.Local(t,x=>list=x.MenuCommands(),"本机列出菜单命令"));
                if (IsDisposed || task!=t) return;
                using(var sheet=new CommandDialog(list))
                {
                    if(sheet.ShowDialog(host)!=DialogResult.OK || task!=t || !t.Valid) return;
                    await Task.Run(()=>owner.Local(t,x=>x.InvokeMenu(sheet.Id),"本机发送了一条菜单命令"));
                    if (!IsDisposed && task==t) host.Report("菜单命令已入队，请核对结果或新打开的窗口。");
                }
            }
            catch(Exception ex){if(!IsDisposed && task==t) host.Report(ex.Message,true);}
            finally {if(!IsDisposed && task==t){local=false;host.Sync();}}
        }

        private async void Keyboard()
        {
            var t=task;
            if(t==null || (t.Available & Rights.Keyboard)==0 || local) return;
            var owner=host.Controller;
            owner.PauseIfConnected(t);
            local=true;
            host.Sync();
            try
            {
                System.Collections.Generic.Dictionary<string,object>[] list=null;
                await Task.Run(()=>owner.Local(t,x=>list=x.KeyTargets(),"本机列出按键目标"));
                if (IsDisposed || task!=t) return;
                using(var sheet=new KeyDialog(list))
                {
                    if(sheet.ShowDialog(host)!=DialogResult.OK || task!=t || !t.Valid) return;
                    bool verified=false;
                    await Task.Run(()=>owner.Local(t,x=>verified=x.AppKey(sheet.Target,sheet.Command,sheet.Value),
                        "本机执行一次按键或编辑"));
                    if(!IsDisposed && task==t) host.Report(verified ? "已读回并核对文字和选区。" :
                        "已发送一次导航消息，请核对结果，勿重复操作。");
                }
            }
            catch(Exception ex){if(!IsDisposed && task==t) host.Report(ex.Message,true);}
            finally {if(!IsDisposed && task==t){local=false;host.Sync();}}
        }

        private async void SelectPoint()
        {
            var t=task;
            if (t==null || (t.Available & Rights.Pointer)==0 || local) return;
            host.Controller.PauseIfConnected(t);
            local=true;
            host.Sync();
            try
            {
                Frame source=null;
                await Task.Run(()=>host.Controller.Local(t,x=>source=x.Capture(true),"本机核对待操作画面"));
                if (IsDisposed || task!=t) return;
                using(var sheet=new PointDialog(source))
                {
                    if (sheet.ShowDialog(host)!=DialogResult.OK || task!=t || !t.Valid) return;
                    var from=sheet.From; var to=sheet.To; string gesture=sheet.Gesture;
                    await Task.Run(()=>host.Controller.Local(t,x=>x.Pointer(source.Ticket,gesture,from.X,from.Y,to.X,to.Y),
                        gesture=="drag_across" ? "本机执行一次跨控件拖动" : "本机执行一次指针操作"));
                    if (!IsDisposed && task==t) host.Report("已发送一次操作，请核对实际结果。");
                }
            }
            catch(Exception ex){ if (!IsDisposed && task==t) host.Report(ex.Message,true); }
            finally {if (!IsDisposed && task==t) {local=false;host.Sync();}}
        }

        private void VerifyLocally()
        {
            var t=task;
            if (local || t==null || t.LocalBrowser==null || !t.LocalBrowser.LocalVerification) return;
            var owner=host.Controller;
            if (owner.State().Space!=t) return;
            local=true;
            watch.Checked=false;
            owner.Pause(true);
            owner.Record("本人打开验证视图，助手已暂停");
            try
            {
                using (var dialog=new VerificationDialog(owner,t)) dialog.ShowDialog(host);
            }
            finally
            {
                if (!IsDisposed && t==task)
                {
                    local=false;
                    requested=-1;
                    host.Report("请核对页面，确认后点击「恢复助手」。");
                    host.Sync();
                }
            }
        }

        private async void Inspect(bool exportDocument=false)
        {
            var t = task;
            if (t == null || !t.IsLive || local) return;
            host.Controller.PauseIfConnected(t);
            local = true;
            host.Sync();
            try
            {
                System.Collections.Generic.Dictionary<string, object> snapshot = null;
                await Task.Run(() => host.Controller.Local(t, x => snapshot = x.Inspect(0), "本机读取控件清单"));
                if (IsDisposed || t != task) return;
                if (exportDocument)
                {
                    if (t.CodeEditor && t.Valid && Equals(snapshot["truncated"],false))
                        host.SaveText("LightSpace",(string)snapshot["text"]);
                    return;
                }
                using (var sheet = new ControlDialog(snapshot))
                {
                    if (sheet.ShowDialog(host) != DialogResult.OK || task != t || !t.Valid) return;
                    await Task.Run(() => host.Controller.Local(t, x => x.Act(sheet.Id, sheet.Action, sheet.Value),
                        sheet.Action == "invoke" ? "本机调用控件" : "本机填写文字"));
                    if (!IsDisposed && t == task) host.Report("已发送操作，请重新读取控件或查看画面核对结果。");
                }
            }
            catch (Exception ex) { if (!IsDisposed && t == task) host.Report(ex.Message, true); }
            finally
            {
                if (!IsDisposed && t == task) { local = false; host.Sync(); }
            }
        }

        internal void ShowReview()
        {
            if (task!=null && task.PythonProject && task.Programs.Pending!=null) project.Open();
            else if (task!=null && task.Lab!=null && task.Lab.Pending!=null) Lab.ShowReview();
        }

        private void EditNote()
        {
            var current = task;
            if (current == null) return;
            host.Controller.PauseIfConnected(current);
            host.Sync();
            using (var editor = new TaskDialog(SpaceKind.Note, current))
                if (editor.ShowDialog(host) == DialogResult.OK && task == current)
                    Change(x => x.SetNote(editor.Choices.NoteTitle, editor.Choices.NoteBody), "本机更新便笺");
        }

        private void Switch(int offset)
        {
            var t = task;
            if (t == null) return;
            int destination = t.Page + offset;
            if (destination < 1 || destination > t.PageCount) return;
            if (t.IsLive) host.Controller.PauseIfConnected(t);
            Change(x => x.ShowPage(destination), offset == 0 ? "本机重新打开起始页" : "本机翻页");
        }

        private void Take(bool automatic = false)
        {
            Change(x => x.Capture(), watch.Checked ? null : "本机刷新预览", automatic);
        }

        private async void Change(Action<Workspace> action, string activity, bool automaticPreview = false)
        {
            var t = task;
            if (t == null || local) return;
            local = true;
            requested = t.Revision;
            host.Sync();
            try
            {
                bool completed = await Task.Run(() => host.Controller.Local(t, action, activity, automaticPreview));
                if (IsDisposed || task != t) return;
                if (!completed)
                {
                    // A command arrived after Sync. Keep observation enabled,
                    // and render only the newest state once the task is free.
                    requested = -1;
                    autoDue = clock.ElapsedMilliseconds + 200;
                    return;
                }
                problem = null;
            }
            catch (Exception ex)
            {
                if (IsDisposed || task != t) return;
                problem = ex.Message;
                watch.Checked = false;
                if (t.LastFrame == null)
                {
                    displayed = null;
                    picture.UpdateImage(null, t.Kind==SpaceKind.Application ?
                        "当前窗口无法预览，可读取控件或切换窗口。" : "本次操作未获得画面");
                }
                host.Controller.Record("本机预览或更新未完成");
                host.Report(problem, true);
            }
            finally
            {
                if (task == t && !IsDisposed)
                {
                    due = clock.ElapsedMilliseconds + 2000;
                    local = false;
                    host.Sync();
                }
            }
        }
    }
}
