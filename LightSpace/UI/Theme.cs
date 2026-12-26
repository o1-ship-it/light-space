using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LightSpace
{
    internal enum Glyph { None, Brand, Home, Key, History, Note, Folder, Picture, Book, Plus, Play, Stop, Pause, Refresh, Save, Back, Next, Tray, Help, Check, Link, Lock, Edit, Globe, Application }
    internal enum Tone { Normal, Accent, Danger, Quiet, Rail, RailActive, Tint, Light }

    // Sizes below use logical pixels. Use System DPI once, including for the private test desktop.
    internal static class Ui
    {
        internal static readonly Color Ink = Hex(0x172d36), Muted = Hex(0x536975), Dim = Hex(0x6c818e);
        internal static readonly Color Paper = Hex(0xf3f6f8), Border = Hex(0xdbe4e8), Soft = Hex(0xe7f4f0);
        internal static readonly Color Accent = Hex(0x087661), Deep = Hex(0x07584c), Rail = Hex(0x142f38);
        internal static readonly Color RailHover = Hex(0x22444e), RailOn = Hex(0x2c5359), Mint = Hex(0x73e1bd);
        internal static readonly Color Red = Hex(0xb63837), Pink = Hex(0xffeded), Amber = Hex(0x9a570e);
        internal static readonly Color[] Tones = { Hex(0x477395), Hex(0xb66a19), Hex(0x4261b1), Hex(0x7852ac), Accent, Hex(0x975378) };
        internal static readonly Color[] Tints = { Hex(0xeaf2f6), Hex(0xfef3e3), Hex(0xe9f0fb), Hex(0xf2ebfc), Soft, Hex(0xfaebf1) };
        private static readonly Dictionary<int, Font> fonts = new Dictionary<int, Font>();
        private static float scale = 1;
        [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
        internal static void Start(float scaleForTest = 0)
        {
            SetProcessDPIAware();
            scale = scaleForTest > 0 ? scaleForTest : Math.Max(1f, GetDpiForSystem() / 96f);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
        }

        internal static void Release()
        {
            foreach (var f in fonts.Values) f.Dispose();
            fonts.Clear();
        }

        internal static int U(int value) { return (int)Math.Round(value * scale); }
        internal static int L(int value) { return (int)Math.Round(value / scale); }
        internal static Size Size(int w, int h) { return new Size(U(w), U(h)); }
        internal static Rectangle Box(int x, int y, int w, int h)
        {
            return new Rectangle(U(x), U(y), Math.Max(0, U(x + w) - U(x)), Math.Max(0, U(y + h) - U(y)));
        }

        internal static void Place(this Control c, int x, int y, int w, int h)
        {
            Rectangle rect = Box(x, y, w, h);
            if (c.Bounds != rect) c.Bounds = rect;
        }

        internal static void Set(this Control c, string text)
        {
            if (c.Text != text) c.Text = text;
        }

        internal static Font Face(int px, bool bold = false)
        {
            int key = bold ? -px : px;
            Font f;
            if (!fonts.TryGetValue(key, out f))
                fonts.Add(key, f = new Font("Microsoft YaHei UI", px * scale, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel));
            return f;
        }

        internal static Color Hex(int rgb) { return Color.FromArgb(unchecked((int)0xff000000) | rgb); }

        internal static T Add<T>(this Control parent, T child) where T : Control
        {
            parent.Controls.Add(child);
            return child;
        }

        internal static Label TextLabel(Control parent, string text, int size = 14, bool bold = false, Color? ink = null)
        {
            return parent.Add(new Label { AutoSize = false, UseMnemonic = false, Text = text, BackColor = Color.Transparent,
                Font = Face(size, bold), ForeColor = ink ?? Ink, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true });
        }

        internal static ActionButton Button(Control parent, string text, EventHandler handler,
            Tone tone = Tone.Normal, Glyph icon = Glyph.None)
        {
            var b = parent.Add(new ActionButton(text, tone, icon));
            if (handler != null) b.Click += handler;
            return b;
        }

        internal static CheckBox Check(Control parent, string text, bool value = false)
        {
            return parent.Add(new CheckBox { Text = text, Checked = value, AutoSize = false, Font = Face(14),
                ForeColor = Ink, UseMnemonic = false, BackColor = Color.Transparent });
        }

        internal static TextBox Input(Control parent, bool multiline = false, bool readOnly = false)
        {
            return parent.Add(new TextBox { Multiline = multiline, ReadOnly = readOnly, Font = Face(14),
                ForeColor = Ink, BackColor = readOnly ? Paper : Color.White, BorderStyle = BorderStyle.FixedSingle,
                ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None, AutoSize = false, AcceptsReturn = multiline,
                ShortcutsEnabled = !readOnly, AllowDrop = false, WordWrap = true, MaxLength = 262144 });
        }

        internal static ComboBox Combo(Control parent, params string[] items)
        {
            var combo = parent.Add(new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = Face(14),
                BackColor = Color.White, ForeColor = Ink, IntegralHeight = true });
            combo.Items.AddRange(items);
            if (items.Length != 0) combo.SelectedIndex = 0;
            return combo;
        }

        internal static void Rounded(Graphics g, Rectangle r, int radius, Color fill, Color? stroke = null)
        {
            r.Width--;
            r.Height--;
            if (r.Width < 1 || r.Height < 1) return;
            int d = Math.Max(1, Math.Min(Math.Min(r.Width, r.Height), radius * 2));
            using (var path = new GraphicsPath())
            {
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                if (stroke.HasValue)
                    using (var p = new Pen(stroke.Value)) g.DrawPath(p, path);
            }
        }

        internal static void Draw(Graphics g, string text, int size, bool bold, Color color, Rectangle r,
            TextFormatFlags align = TextFormatFlags.Left)
        {
            TextRenderer.DrawText(g, text, Face(size, bold), r, color,
                TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | align);
        }

        // One vector source for the executable icon and UI symbols.
        internal static void Mark(Graphics g, Glyph icon, Color color, int x, int y, int size)
        {
            if (icon == Glyph.None) return;
            var saved = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(x, y);
            g.ScaleTransform(size / 24f, size / 24f);
            using (var p = new Pen(color, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var brush = new SolidBrush(color))
            {
                Action<float, float, float, float> line = (a, b, c, d) => g.DrawLine(p, a, b, c, d);
                switch (icon)
                {
                    case Glyph.Brand:
                        using (var b = new SolidBrush(Color.FromArgb(120, color)))
                            g.FillPolygon(b, new PointF[] { new PointF(3, 8), new PointF(12, 3), new PointF(21, 8),
                                new PointF(12, 13) });
                        g.FillPolygon(brush, new PointF[] { new PointF(3, 10), new PointF(11, 14.4f), new PointF(11, 22), new PointF(3, 17.4f) });
                        g.FillPolygon(brush, new PointF[] { new PointF(13, 14.4f), new PointF(21, 10), new PointF(21, 13.6f), new PointF(13, 18) });
                        g.FillPolygon(brush, new PointF[] { new PointF(13, 19.6f), new PointF(21, 15.2f), new PointF(21, 17.5f), new PointF(13, 22) });
                        break;
                    case Glyph.Home:
                        g.DrawRectangle(p, 3, 3, 7, 7); g.DrawRectangle(p, 14, 3, 7, 7);
                        g.DrawRectangle(p, 3, 14, 7, 7); g.DrawRectangle(p, 14, 14, 7, 7); break;
                    case Glyph.Key: case Glyph.Lock:
                        g.DrawRectangle(p, 4, 10, 16, 11); g.DrawArc(p, 7, 2, 10, 10, 180, 180);
                        line(7, 7, 7, 10); line(17, 7, 17, 10); line(12, 14, 12, 17); break;
                    case Glyph.History:
                        g.DrawArc(p, 3, 3, 18, 18, 180, 340); line(12, 6, 12, 12); line(12, 12, 16, 14);
                        line(1, 9, 3, 12); line(3, 12, 6, 10); break;
                    case Glyph.Note:
                        g.DrawPolygon(p, new Point[] { new Point(4,3),new Point(20,3),new Point(20,15),new Point(14,21),new Point(4,21) });
                        line(14, 21, 14, 15); line(14, 15, 20, 15); line(8, 8, 16, 8); line(8, 12, 12, 12); break;
                    case Glyph.Folder:
                        g.DrawPolygon(p, new Point[] { new Point(2,5), new Point(9,5), new Point(11,8), new Point(22,8),
                            new Point(22,20), new Point(2,20) }); line(2, 11, 22, 11); break;
                    case Glyph.Globe:
                        g.DrawEllipse(p, 2, 2, 20, 20); g.DrawEllipse(p, 7.5f, 2, 9, 20);
                        line(3, 8, 21, 8); line(3, 16, 21, 16); break;
                    case Glyph.Application:
                        g.DrawRectangle(p, 2, 3, 20, 18); line(2, 9, 22, 9);
                        line(6,6,7,6); line(10,6,11,6); line(9,9,9,21); break;
                    case Glyph.Picture:
                        g.DrawRectangle(p, 2, 4, 20, 16); g.DrawEllipse(p, 6, 8, 3, 3);
                        line(4, 19, 9, 14); line(9, 14, 12, 17); line(12, 17, 17, 11); line(17, 11, 21, 16); break;
                    case Glyph.Book:
                        g.DrawPolygon(p, new Point[] { new Point(2,4), new Point(12,6), new Point(22,4), new Point(22,19),
                            new Point(12,21), new Point(2,19) }); line(12,6,12,21); break;
                    case Glyph.Plus: line(4,12,20,12); line(12,4,12,20); break;
                    case Glyph.Stop: g.FillRectangle(brush, 5, 5, 14, 14); break;
                    case Glyph.Pause: g.FillRectangle(brush, 5, 4, 5, 16); g.FillRectangle(brush, 14, 4, 5, 16); break;
                    case Glyph.Play: g.FillPolygon(brush, new Point[] { new Point(6, 3), new Point(20,12), new Point(6,21) }); break;
                    case Glyph.Refresh:
                        g.DrawArc(p, 3, 3, 18, 18, -10, 325); line(18.5f,5.6f,18.5f,1); line(18.5f,5.6f,14,5.6f); break;
                    case Glyph.Save:
                        line(12,2,12,15); line(7,10,12,15); line(12,15,17,10); line(3,15,3,21); line(3,21,21,21); line(21,21,21,15); break;
                    case Glyph.Tray:
                        line(4,8,4,20); line(4,20,20,20); line(20,20,20,8); line(12,2,12,15); line(8,11,12,15); line(12,15,16,11); break;
                    case Glyph.Edit:
                        g.DrawPolygon(p, new Point[] { new Point(4,16),new Point(17,3),new Point(21,7),new Point(8,20),new Point(3,21) }); line(14,6,18,10); break;
                    case Glyph.Check: line(3,12,9,18); line(9,18,21,6); break;
                    case Glyph.Back: line(14,5,7,12); line(7,12,14,19); break;
                    case Glyph.Next: line(9,5,16,12); line(16,12,9,19); break;
                    case Glyph.Link:
                        g.DrawArc(p, 2, 8, 10, 12, 45, 230); g.DrawArc(p, 12, 4, 10, 12, 225, 230);
                        line(8,15,16,9); break;
                    case Glyph.Help:
                        g.DrawEllipse(p, 3, 3, 18, 18); g.DrawArc(p, 9, 7, 6, 6, 195, 250); line(12,13,12,14); g.FillEllipse(brush, 11, 16, 2, 2); break;
                }
            }
            g.Restore(saved);
        }
    }

    internal class Surface : Panel
    {
        internal Color? Fill { get; set; }
        internal Color? Stroke { get; set; }
        internal int Radius = 14;
        internal Surface()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Fill.HasValue)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                Ui.Rounded(e.Graphics, ClientRectangle, Ui.U(Radius), Fill.Value, Stroke);
            }
            base.OnPaint(e);
        }
    }

    internal class ActionButton : Button
    {
        internal Tone Style;
        internal Glyph Symbol;
        protected bool hover, pressed;
        internal ActionButton(string text, Tone tone, Glyph icon)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor |
                ControlStyles.ResizeRedraw, true);
            Text = text;
            Style = tone;
            Symbol = icon;
            Cursor = Cursors.Hand;
            Font = Ui.Face(14);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            FlatAppearance.MouseDownBackColor = FlatAppearance.MouseOverBackColor = Color.Transparent;
            UseMnemonic = false;
            UseVisualStyleBackColor = false;
            BackColor = Color.Transparent;
            Margin = Padding.Empty;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected void PaintBase(Graphics g)
        {
            // ButtonBase can reuse an opaque double buffer between controls. Always
            // initialize it, including pixels outside this button's rounded corners.
            for (Control parent = Parent; parent != null; parent = parent.Parent)
            {
                var panel = parent as Surface;
                if (panel != null && panel.Fill.HasValue) { g.Clear(panel.Fill.Value); return; }
                if (parent.BackColor.A == 255) { g.Clear(parent.BackColor); return; }
            }
            g.Clear(Ui.Paper);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            PaintBase(g);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool rail = Style == Tone.Rail || Style == Tone.RailActive;
            bool active = Enabled && (hover || pressed || Focused && ShowFocusCues);
            Color? fill = null, border = null;
            Color ink = Ui.Ink;
            switch (Style)
            {
                case Tone.Accent: fill = active ? Ui.Deep : Ui.Accent; ink = Color.White; break;
                case Tone.Danger: fill = active ? Ui.Red : Ui.Pink; ink = active ? Color.White : Ui.Red; break;
                case Tone.Normal: fill = active ? Ui.Paper : Color.White; border = active ? Ui.Accent : Ui.Border; break;
                case Tone.Quiet: if (active) fill = Ui.Soft; ink = Ui.Accent; break;
                case Tone.Tint: fill = active ? Ui.Hex(0xd0e8e0) : Ui.Soft; ink = Ui.Deep; break;
                case Tone.Light: fill = Color.White; ink = Ui.Deep; if (active) border = Ui.Accent; break;
                case Tone.Rail: if (active) fill = Ui.RailHover; ink = Ui.Hex(0xd3e4e8); break;
                case Tone.RailActive: fill = Ui.RailOn; ink = Ui.Mint; break;
            }
            if (!Enabled) { ink = Ui.Hex(0x8b9da4); fill = rail ? Ui.Rail : Ui.Paper; border = null; }
            if (fill.HasValue) Ui.Rounded(g, ClientRectangle, Ui.U(9), fill.Value, border);
            int icon = Symbol == Glyph.None ? 0 : Ui.U(rail ? 19 : 17);
            int gap = icon > 0 && Text.Length != 0 ? Ui.U(8) : 0;
            int size = rail ? 15 : 14;
            bool bold = Style == Tone.Accent || Style == Tone.RailActive;
            int length = Text == "" ? 0 : TextRenderer.MeasureText(g, Text, Ui.Face(size, bold), new Size(4096, Ui.U(32)),
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
            int start = rail ? Ui.U(16) : Math.Max(Ui.U(3), (Width - length - icon - gap) / 2);
            if (icon != 0) Ui.Mark(g, Symbol, ink, start, (Height - icon) / 2, icon);
            int x = start + icon + gap;
            if (length > 0) Ui.Draw(g, Text, size, bold, ink, new Rectangle(x, 0, Width - x, Height));
            if (ShowFocusCues && Focused) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -4, -4), ink, fill ?? Color.White);
        }
    }
}
