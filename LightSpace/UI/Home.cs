using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LightSpace
{
    internal sealed class LaunchCard : ActionButton
    {
        private readonly int index;
        private static readonly Glyph[] icons = { Glyph.Note, Glyph.Folder, Glyph.Picture, Glyph.Book, Glyph.Globe, Glyph.Application };
        private static readonly string[] first = {
            "给助手一张独立的便笺。", "把选定的文本交给助手整理。", "共享已有窗口，前台操作让位", "在专用视图中阅读静态正文。",
            "独立 Firefox 或当前账户浏览器", "独立账户优先，可选同账户后台" };
        private static readonly string[] second = {
            "可编辑、翻页和保存画面", "原件只读，结果由你另存", "只共享你选的一扇，停止后仍保留", "从离线示例或公开网址开始",
            "Chrome 和 Edge 使用你的文件权限", "同账户运行不隔离文件权限" };

        internal LaunchCard(int i) : base(Workspace.Label((SpaceKind)i), Tone.Normal, icons[i])
        {
            index = i;
            AccessibleDescription = first[i] + second[i];
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            PaintBase(g);
            bool active = Enabled && (hover || ShowFocusCues && Focused);
            int w = Ui.L(Width), h = Ui.L(Height);
            int margin = h < 147 ? 16 : 23;
            int tag = h < 125 ? 32 : 42;
            bool compact = h < 108;
            int y = Math.Max(4, (h - tag - (compact ? 28 : 56)) / 2);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Ui.Rounded(g, ClientRectangle, Ui.U(15), pressed ? Ui.Paper : Color.White,
                active ? Ui.Tones[index] : Ui.Border);
            Ui.Rounded(g, Ui.Box(margin, y, tag, tag), Ui.U(11), Ui.Tints[index]);
            Ui.Mark(g, Symbol, Ui.Tones[index], Ui.U(margin + (tag - 23) / 2), Ui.U(y + (tag - 23) / 2), Ui.U(23));
            Ui.Draw(g, Text, h < 125 ? 17 : 19, true, Ui.Ink, Ui.Box(margin + tag + 13, y, w - margin - tag - 60, tag));
            Ui.Mark(g, Glyph.Next, active ? Ui.Tones[index] : Ui.Dim, Ui.U(w - margin - 18), Ui.U(y + tag / 2 - 9), Ui.U(18));
            int firstLine = y + tag + (compact ? 3 : h < 127 ? 5 : 10);
            Ui.Draw(g, first[index], 14, false, Ui.Muted, Ui.Box(margin, firstLine, w - 2 * margin, 24));
            if (!compact) Ui.Draw(g, second[index], 14, false, Ui.Muted, Ui.Box(margin, firstLine + 24, w - 2 * margin, 24));
        }
    }

    // A proposal alone never creates a workspace. The local operator selects
    // the target first, then reviews the actual identity and effective rights.
    internal sealed class SetupRequest : Surface
    {
        private readonly Label title, code, purpose, details, hint, policy;
        private readonly ActionButton choose, reject, library, approveBrowser;
        private BrowserOffer browserOffer;
        private AppEntry match;
        private Proposal shown;
        private readonly TextBox target;
        private readonly CheckBox currentConsent;
        private bool CurrentQuick { get { return quick && shown!=null && shown.ExecutionMode=="current_user"; } }
        private bool quick;
        private string current;
        private SpaceKind mode;
        private readonly AppLibrary catalog;

        internal SetupRequest(ManagerForm manager, AppLibrary apps=null)
        {
            catalog=apps ?? AppLibrary.Local;
            Fill=Color.White;
            Stroke=Ui.Border;
            title=Ui.TextLabel(this,"",21,true);
            code=Ui.TextLabel(this,"",20,true,Ui.Deep);
            code.TextAlign=ContentAlignment.MiddleRight;
            purpose=Ui.TextLabel(this,"",16,true);
            purpose.UseMnemonic=false;
            details=Ui.TextLabel(this,"",15,false,Ui.Deep);
            hint=Ui.TextLabel(this,"",14,false,Ui.Muted);
            policy=Ui.TextLabel(this,"",14,false,Ui.Muted);
            policy.Click+=delegate {
                if (browserOffer!=null && !shown.PublicHttps && browserOffer.Verification)
                    MessageBox.Show(manager,VerificationScope.Notice(new[]{browserOffer.Site}),
                        "本次验证站点",MessageBoxButtons.OK,MessageBoxIcon.Information);
            };
            target=Ui.Input(this,false,true);
            target.AccessibleName="核对本次启动目标";
            library=Ui.Button(this,"应用库",delegate
            {
                if (shown==null) return;
                using (var dialog=new AppLibraryDialog(shown.AppName)) dialog.ShowDialog(manager);
                shown=null;
                manager.Sync();
            },Tone.Normal,Glyph.Folder);
            approveBrowser=Ui.Button(this,"批准浏览器",async delegate
            {
                var state=manager.Controller.State();
                var offer=browserOffer;
                if (offer==null || current==null || state.Code!=current || state.Request!=shown ||
                    state.Space!=null || state.Starting || state.Stopping) return;
                var request = shown;
                var token = current;
                try
                {
                    var options = offer.Launch(request);
                    // The button and the inline scope refer to this exact immutable offer.
                    options.LocalVerification = offer.Verification;
                    if (shown != request || current != token) return;
                    await manager.BeginTask(options,token);
                }
                catch(InvalidOperationException ex) { manager.Report(ex.Message,true); }
            },Tone.Accent,Glyph.Next);
            approveBrowser.Visible=false;
            currentConsent=Ui.Check(this,"本次用我的账户");
            currentConsent.ForeColor=Ui.Amber;
            currentConsent.Visible=false;
            choose=Ui.Button(this,"选择目标",async delegate
            {
                var check=manager.Controller.State();
                if(current==null || check.Code!=current || check.Request!=shown || check.Space!=null) return;
                if (shown.PublicHttps) return;
                if(!quick) { manager.Choose(mode); return; }
                if(CurrentQuick && (!currentConsent.Checked || match==null || match.IndependentOnly)) return;
                try
                {
                    var options = match!=null ? match.Launch(shown) : new Options {
                        Kind=SpaceKind.Browser, UseAgent=true, Engine=shown.BrowserEngine??"firefox", Pages=new[]{shown.StartUrl}, Minutes=shown.Minutes };
                    if(!shown.AllowsIdentity(options.UseAgent)) throw new InvalidOperationException("运行账户与申请不符。");
                    // A failed launch must not pre-consent a second attempt.
                    currentConsent.Checked=false;
                    await manager.BeginTask(options,current);
                }
                catch(InvalidOperationException ex) { manager.Report(ex.Message,true); }
            },Tone.Accent,Glyph.Next);
            currentConsent.CheckedChanged+=delegate { if(CurrentQuick) choose.Enabled=currentConsent.Checked && match!=null && !match.IndependentOnly; };
            reject=Ui.Button(this,"拒绝",delegate
            {
                if(current!=null && !manager.Controller.Revoke(current)) manager.Report("申请已变化，请核对当前连接。",true);
                manager.Sync();
            },Tone.Danger);
            Resize+=delegate
            {
                int w=Ui.L(Width),h=Ui.L(Height),gap=h<395?20:30;
                title.Place(gap,gap,w-2*gap-163,36);
                code.Place(w-gap-161,gap,161,36);
                purpose.Place(gap,gap+48,w-2*gap,54);
                details.Place(gap,gap+110,w-2*gap,40);
                hint.Place(gap,gap+151,w-2*gap,29);
                target.Place(gap,gap+183,w-2*gap,30);
                policy.Place(gap,gap+215,w-2*gap,Math.Max(25,h-gap*2-258));
                library.Place(gap,h-gap-40,108,40);
                approveBrowser.Place(gap,h-gap-40,Math.Min(210,w-2*gap-274),40);
                currentConsent.Place(gap+118,h-gap-40,Math.Max(0,w-2*gap-390),40);
                choose.Place(w-gap-156,h-gap-40,156,40);
                reject.Place(w-gap-266,h-gap-40,98,40);
            };
        }

        internal void UpdateRequest(Snapshot state)
        {
            var request=state.Request;
            if(current!=state.Code || shown!=request) currentConsent.Checked=false;
            current=state.Code;
            mode=(SpaceKind)Enum.Parse(typeof(SpaceKind),request.Mode,true);
            var label=Workspace.Label(mode);
            bool failed=false;
            if (shown!=request)
            {
                match=null;
                shown=request;
                if (request.AppName!=null)
                    try {match=catalog.Lookup(request.AppName);}
                    catch {failed=true;}
                browserOffer=BrowserOffer.From(request);
                quick=match!=null || (browserOffer==null && request.StartUrl!=null && request.RequireAgent);
                target.Text=browserOffer!=null ? browserOffer.Name+"   ·   "+browserOffer.Route+"   ·   "+browserOffer.Site :
                    match!=null ? match.Offer(request.RequireAgent) :
                    request.StartUrl!=null ? request.StartUrl :
                    request.AppName!=null ? (failed ? "本机记录不可用" : "未匹配名称。可在应用库中添加，或手动选择本次程序。") :
                    mode==SpaceKind.Window ? "只共享本人指定的一扇窗口。关闭共享不会结束外部程序。" : "由本人选择本次目标。";
                target.Select(0,0);
            }
            approveBrowser.Visible=browserOffer!=null;
            approveBrowser.Symbol=request.PublicHttps ? Glyph.None : Glyph.Next;
            if (browserOffer!=null) approveBrowser.Set("批准 "+browserOffer.Name+
                (request.PublicHttps?" 跨站 HTTPS":browserOffer.Verification?" 含验证站点":
                 browserOffer.Port!=null?" + 代理":" 直连"));
            choose.Visible=!request.PublicHttps && !(browserOffer!=null && request.RequireAgent);
            choose.Style=browserOffer!=null ? Tone.Normal : Tone.Accent;
            bool conflict=CurrentQuick && match!=null && match.IndependentOnly;
            currentConsent.Visible=CurrentQuick && !conflict;
            choose.Enabled=!conflict && (!CurrentQuick || currentConsent.Checked);
            target.Visible=true;
            library.Visible=mode==SpaceKind.Application;
            title.Set(browserOffer!=null ? (request.StartUrl==null?"本机快捷启动 · ":"启动申请 · ")+new Uri(browserOffer.Site).IdnHost :
                BrowserEngines.ExplicitIndependent(request.BrowserEngine) ? "独立 "+BrowserEngines.Description(request.BrowserEngine) : request.BrowserEngine!=null ? "同账户浏览器" : request.AppName!=null ? (AppLibrary.Temporary ? "临时联调 · " : "启动申请 · ")+request.AppName : request.StartUrl!=null ? "Firefox · "+new Uri(request.StartUrl).Host : "准备"+label);
            code.Set(current);
            purpose.Set("助手说明    "+request.Purpose);
            details.Set("申请    "+Coordinator.Describe(request.Requested)+"    ·    "+request.Minutes+" 分钟"+
                ((request.Requested & Rights.View)==0 ? "" : request.Single ? "    ·    仅一张图" : "    ·    多次取图"));
            bool own=request.ExecutionMode=="current_user";
            string identity=mode==SpaceKind.Window ? "已有窗口共享 · 当前账户" :
                own ? "同账户后台 · 当前账户" : request.RequireAgent ? "独立账户 · LightSpaceAgent" : "请在下一步确认执行账户";
            hint.Set(identity+"    ·    核对码剩余 "+state.PairSeconds+" 秒");
            hint.ForeColor=policy.ForeColor=own || mode==SpaceKind.Window ? Ui.Amber : Ui.Muted;
            policy.Cursor=browserOffer!=null && !request.PublicHttps && browserOffer.Verification ? Cursors.Hand : Cursors.Default;
            policy.Set(browserOffer!=null && request.RequireAgent ?
                (request.PublicHttps ? "跨站 HTTPS · 断开即结束。" : "仅起始站点。")+
                (browserOffer.Port!=null ? "独立账户会使用所示本机代理，由代理最终解析。" : "使用独立 "+browserOffer.Name+" 临时配置。") :
                browserOffer!=null ? (request.PublicHttps ?
                "跨站 HTTPS · 可访问外站和资源。文件不隔离。"+(browserOffer.Port!=null?"由代理最终解析。":"断开即结束。") :
                browserOffer.Verification ? "百度及 7 个验证主机（点击查看）· 文件不隔离。仅起始页可选手动设置。" :
                "仅起始站点 · 用你的账户启动，文件不隔离。请核对网址、网络方式和权限。") :
                conflict ? "本机记录仅支持独立账户。请拒绝后按独立账户重新申请。" :
                match!=null && match.PythonProject ? "独立账户编辑两份临时文件。运行 Python 需追加权限，每次由你单独审查源码和输入。" :
                (request.Requested & Rights.Press)!=0 ? "无图按下含 Qt 设置项，可改动或提交数据。程序可联网。"+
                    (quick && AppLibrary.Temporary ? "断开时自动关闭临时任务。" : "新增权限须再批准。") :
                own ? "不隔离文件权限。程序可以用你的权限读写文件和访问网络。仅在信任该程序时批准。" :
                quick ? request.StartUrl!=null ? "将访问以上网址，同主机下的内容也可能加载。请核对完整地址。" :
                (AppLibrary.Temporary ? "仅限本次联调。程序可联网，断开时自动关闭临时任务。" : "仅授予列出的权限。程序可联网，新增操作需另行批准。") :
                mode==SpaceKind.Window ? "由你选择一扇窗口。控件操作可能修改真实内容，窗口处于前台时暂停操作。" :
                "尚未授权。请先选择目标并核对权限。");
            choose.Set(browserOffer!=null ? "手动设置" : CurrentQuick ? "批准同账户启动" : quick ? "批准并启动" : mode==SpaceKind.Browser ? "选择浏览器" : mode==SpaceKind.Application ? "选择应用" : "选择目标");
        }
    }

    internal sealed class Home : Surface
    {
        private readonly Surface intro;
        private readonly Label title, note;
        private readonly ActionButton quick, lab;
        private readonly LaunchCard[] cards = new LaunchCard[6];
        internal Home(ManagerForm host)
        {
            intro = this.Add(new Surface { Fill = Ui.Hex(0xe0f1ec), Radius = 15 });
            title = Ui.TextLabel(intro, "浏览器和应用可一起开", 18, true, Ui.Deep);
            note = Ui.TextLabel(intro, "", 14, false, Ui.Deep);
            lab = Ui.Button(intro, "实验室 · 代码与报告", delegate { host.Choose(SpaceKind.Lab); }, Tone.Accent, Glyph.Play);
            quick = Ui.Button(intro, "快速体验", async delegate { await host.BeginTask(new Options { Kind = SpaceKind.Note, Minutes = 3, UseAgent = false }); }, Tone.Normal);
            int[] order = { 4, 5, 2, 0, 1, 3 };
            for (int i = 0; i < cards.Length; i++)
            {
                int index = order[i];
                cards[i] = this.Add(new LaunchCard(index));
                cards[i].Click += delegate { host.Choose((SpaceKind)index); };
            }
            Resize += delegate { Arrange(); };
        }

        private void Arrange()
        {
            int w = Ui.L(Width), h = Ui.L(Height);
            int gap = h < 440 ? 9 : 15;
            int top = h < 440 ? 68 : 88;
            int left = h < 440 ? 16 : 23;
            intro.Place(0, 0, w, top);
            int labWidth = w >= 670 ? 188 : 167;
            int controls = labWidth + 113 + left;
            title.Place(left, top / 2 - 30, w - controls - left - 8, 30);
            note.Set(w >= 735 ? "快速体验会用当前账户打开三分钟便笺。" : "快速体验使用当前账户。");
            note.Place(left, top / 2 + 2, w - controls - left - 8, 25);
            lab.Place(w - controls, top / 2 - 20, labWidth, 40);
            quick.Place(w - left - 103, top / 2 - 20, 103, 40);
            int cw = (w - gap) / 2, ch = (h - top - 3 * gap) / 3;
            for (int i = 0; i < cards.Length; i++)
                cards[i].Place((i % 2) * (cw + gap), top + gap + (i / 2) * (ch + gap), cw + (i % 2) * ((w - gap) % 2), ch);
        }
    }

    internal sealed class Rail : Panel
    {
        internal readonly ActionButton[] Navigation = new ActionButton[3];
        internal readonly ActionButton Pair;
        private readonly ActionButton help, original, tray;
        internal Rail(ManagerForm host)
        {
            DoubleBuffered = true;
            BackColor = Ui.Rail;
            string[] text = { "工作台", "连接授权", "操作记录" };
            Glyph[] glyphs = { Glyph.Home, Glyph.Key, Glyph.History };
            for (int i = 0; i < Navigation.Length; i++)
            {
                int index = i;
                Navigation[i] = Ui.Button(this, text[i], delegate { host.Navigate(index); }, Tone.Rail, glyphs[i]);
            }
            Pair = Ui.Button(this, "并行任务", delegate { host.PairCommand(); }, Tone.Rail, Glyph.Next);
            Pair.Visible = false;
            original = Ui.Button(this, "打开轻截图", delegate { host.LaunchOriginal(); }, Tone.Rail, Glyph.Picture);
            help = Ui.Button(this, "使用说明", delegate { host.OpenHelp(); }, Tone.Rail, Glyph.Help);
            tray = Ui.Button(this, "放入托盘", delegate { host.HideToTray(); }, Tone.Rail, Glyph.Tray);
            Resize += delegate
            {
                int w = Ui.L(Width), h = Ui.L(Height);
                for (int i = 0; i < 3; i++) Navigation[i].Place(12, 106 + i * 50, w - 24, 43);
                Pair.Place(12, 256, w - 24, Math.Max(0,Math.Min(43, h - 425)));
                original.Place(12, h - 169, w - 24, 40);
                help.Place(12, h - 124, w - 24, 40);
                tray.Place(12, h - 79, w - 24, 40);
                Invalidate();
            };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int w = Ui.L(Width), h = Ui.L(Height), left = w < 175 ? 16 : 23;
            Ui.Mark(e.Graphics, Glyph.Brand, Ui.Mint, Ui.U(left), Ui.U(28), Ui.U(40));
            Ui.Draw(e.Graphics, "轻境", 23, true, Color.White, Ui.Box(left + 49, 20, w - 62, 33));
            Ui.Draw(e.Graphics, "LightSpace", 13, false, Ui.Hex(0xa5c4ca), Ui.Box(left + 50, 52, w - 63, 20));
            using (var p = new Pen(Ui.RailOn))
                e.Graphics.DrawLine(p, Ui.U(24), Ui.U(Math.Max(304,h - 189)), Width - Ui.U(24), Ui.U(Math.Max(304,h - 189)));
        }
    }

    internal sealed class HistoryView : Surface
    {
        private readonly Label caption, count;
        private readonly ListBox list;
        private readonly ActionButton save;
        private readonly ManagerForm host;
        private int previous = -1;
        internal HistoryView(ManagerForm manager)
        {
            host = manager;
            Fill = Color.White;
            Stroke = Ui.Border;
            caption = Ui.TextLabel(this, "本次运行的操作", 17, true);
            count = Ui.TextLabel(this, "", 13, false, Ui.Muted);
            save = Ui.Button(this, "另存记录", delegate { host.SaveText("轻境记录", String.Join("\r\n", host.Controller.History())); }, Tone.Normal, Glyph.Save);
            list = this.Add(new ListBox { BackColor = Color.White, Font = Ui.Face(14), ForeColor = Ui.Ink,
                IntegralHeight = false, BorderStyle = BorderStyle.None, HorizontalScrollbar = true,
                ItemHeight = Ui.U(32), DrawMode = DrawMode.OwnerDrawFixed, AccessibleName = "操作记录" });
            list.DrawItem += delegate(object sender, DrawItemEventArgs e)
            {
                if (e.Index < 0 || e.Index >= list.Items.Count) return;
                using (var b = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? Ui.Soft : e.Index % 2 == 0 ? Ui.Paper : Color.White))
                    e.Graphics.FillRectangle(b, e.Bounds);
                var r = Rectangle.Inflate(e.Bounds, -Ui.U(8), 0);
                string entry = (string)list.Items[e.Index];
                Ui.Draw(e.Graphics, entry, 14, false, entry.Contains("未交付") ? Ui.Amber : Ui.Ink, r);
            };
            Resize += delegate
            {
                int w = Ui.L(Width), h = Ui.L(Height);
                caption.Place(20, 13, w - 170, 30);
                count.Place(20, 43, w - 42, 25);
                save.Place(w - 132, 14, 112, 35);
                list.Place(20, 81, w - 40, h - 98);
            };
        }

        internal void Sync(Snapshot s)
        {
            if (previous == s.LogVersion) return;
            previous = s.LogVersion;
            string[] entries = host.Controller.History();
            save.Enabled = entries.Length > 0;
            count.Text = "最近 " + entries.Length + " / 200 条    ·    仅保存在内存中，不记正文、窗口标题或文件路径。";
            list.BeginUpdate();
            list.Items.Clear();
            list.Items.AddRange(entries);
            list.EndUpdate();
        }
    }
}
