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
            "给助手一张独立的便笺。", "把选定的文本交给助手整理。", "仅共享一个指定窗口的画面。", "在专用视图中阅读静态正文。",
            "Firefox 使用独立账户", "启动新的经典 Windows 程序" };
        private static readonly string[] second = {
            "可编辑、翻页和保存画面", "原件只读，结果由你另存", "支持遮挡截图和定时预览", "从离线示例或公开网址开始",
            "也可用当前账户运行 Chrome 或 Edge", "独立桌面，使用当前账户的文件权限" };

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

    internal sealed class Home : Surface
    {
        private readonly Surface intro;
        private readonly Label title, note;
        private readonly ActionButton quick;
        private readonly LaunchCard[] cards = new LaunchCard[6];
        internal Home(ManagerForm host)
        {
            intro = this.Add(new Surface { Fill = Ui.Hex(0xe0f1ec), Radius = 15 });
            title = Ui.TextLabel(intro, "选择一项后台任务", 18, true, Ui.Deep);
            note = Ui.TextLabel(intro, "", 14, false, Ui.Deep);
            quick = Ui.Button(intro, "快速体验", async delegate { await host.BeginTask(new Options { Kind = SpaceKind.Note, Minutes = 3, UseAgent = false }); }, Tone.Accent, Glyph.Play);
            int[] order = { 4, 5, 0, 1, 2, 3 };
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
            title.Place(left, top / 2 - 30, w - 174, 30);
            note.Set(w >= 620 ? "每次只运行一项。快速体验将用当前账户打开三分钟便笺。" : "快速体验将用当前账户打开三分钟便笺。");
            note.Place(left, top / 2 + 2, w - 174, 25);
            quick.Place(w - left - 122, top / 2 - 20, 122, 40);
            int cw = (w - gap) / 2, ch = (h - top - 3 * gap) / 3;
            for (int i = 0; i < cards.Length; i++)
                cards[i].Place((i % 2) * (cw + gap), top + gap + (i / 2) * (ch + gap), cw + (i % 2) * ((w - gap) % 2), ch);
        }
    }

    internal sealed class Rail : Panel
    {
        internal readonly ActionButton[] Navigation = new ActionButton[3];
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
            original = Ui.Button(this, "打开轻截图", delegate { host.LaunchOriginal(); }, Tone.Rail, Glyph.Picture);
            help = Ui.Button(this, "使用说明", delegate { host.OpenHelp(); }, Tone.Rail, Glyph.Help);
            tray = Ui.Button(this, "放入托盘", delegate { host.HideToTray(); }, Tone.Rail, Glyph.Tray);
            Resize += delegate
            {
                int w = Ui.L(Width), h = Ui.L(Height);
                for (int i = 0; i < 3; i++) Navigation[i].Place(12, 106 + i * 50, w - 24, 43);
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
                e.Graphics.DrawLine(p, Ui.U(24), Ui.U(h - 189), Width - Ui.U(24), Ui.U(h - 189));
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
