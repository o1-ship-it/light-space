using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.Text;
using System.Threading;

namespace LightSpace
{
    // Independent-account reader. Both layout and capture operate on process-owned bitmaps.
    // No input desktop, external window, browser profile, or rendering subprocess is needed.
    internal sealed class StaticReader
    {
        private const int Left = 176, Width = 800, Top = 94, Bottom = 735;
        private static readonly Color Ink = Color.FromArgb(25, 40, 52);
        private static readonly Color Accent = Color.FromArgb(18, 94, 96);
        private static readonly Color Rule = Color.FromArgb(215, 228, 224);
        private readonly string host, page;
        private readonly int range;
        private int offset;
        private readonly List<Line> lines = new List<Line>();
        internal string Text { get; private set; }
        internal bool Truncated { get; private set; }
        internal bool Scrollable { get { return range > 0; } }
        internal int Position { get { return range == 0 ? 0 : (int)Math.Round(100.0 * offset / range); } }

        private struct Line
        {
            internal StaticText.Style Style;
            internal string Value;
            internal int Y;
        }

        private sealed class Fonts : IDisposable
        {
            internal readonly Font Body = new Font("Microsoft YaHei UI", 20, GraphicsUnit.Pixel);
            internal readonly Font Heading = new Font("Microsoft YaHei UI", 24, FontStyle.Bold, GraphicsUnit.Pixel);
            internal readonly Font Title = new Font("Microsoft YaHei UI", 36, FontStyle.Bold, GraphicsUnit.Pixel);
            internal Font For(StaticText.Style style)
            {
                return style == StaticText.Style.Title ? Title : style == StaticText.Style.Heading ? Heading : Body;
            }
            public void Dispose() { Body.Dispose(); Heading.Dispose(); Title.Dispose(); }
        }

        internal StaticReader(string html, string host, int number, int count, CancellationToken cancellation)
        {
            this.host = host;
            page = number + "  /  " + count;
            var article = new StaticText(html, cancellation);
            Truncated = article.Truncated;
            var text = new StringBuilder("轻境  /  静态阅读    ·    " + host + "    " + page);
            int y = 12;
            using (var image = new Bitmap(1, 1))
            using (var canvas = Graphics.FromImage(image))
            using (var fonts = new Fonts())
            using (var format = StringFormat.GenericTypographic)
            {
                canvas.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                format.FormatFlags |= StringFormatFlags.LineLimit;
                foreach (var block in article.Blocks)
                {
                    text.Append("\n\n").Append(block.Value);
                    var font = fonts.For(block.Key);
                    int height = (int)Math.Ceiling(font.GetHeight(canvas));
                    if (block.Key != StaticText.Style.Body && lines.Count != 0) y += 12;
                    for (int i = 0; i < block.Value.Length; )
                    {
                        cancellation.ThrowIfCancellationRequested();
                        // Bound the input to each GDI+ call even for a long unbroken string.
                        int length = Math.Min(160, block.Value.Length - i);
                        if (Char.IsHighSurrogate(block.Value[i + length - 1])) length--;
                        string part = block.Value.Substring(i, length);
                        int fit, rows;
                        canvas.MeasureString(part, font, new SizeF(Width, height + 1), format, out fit, out rows);
                        if (fit > 0 && Char.IsHighSurrogate(part[fit - 1])) fit--;
                        if (fit == 0) fit = Char.IsHighSurrogate(part[0]) ? 2 : 1;
                        lines.Add(new Line { Style = block.Key, Value = part.Substring(0, fit), Y = y });
                        y += height + 8;
                        i += fit;
                        while (i < block.Value.Length && block.Value[i] == ' ') i++;
                    }
                    y += 10;
                }
            }
            if (Truncated) text.Append("\n\n静态阅读已截断，部分内容未显示。");
            Text = text.ToString();
            range = Math.Max(0, y - (Bottom - Top));
        }

        internal bool Scroll(int position)
        {
            int target = (int)Math.Round(range * (position / 100.0));
            if (offset == target) return false;
            offset = target;
            return true;
        }

        internal Bitmap Capture()
        {
            var image = new Bitmap(1152, 800);
            try
            {
                using (var canvas = Graphics.FromImage(image))
                using (var fonts = new Fonts())
                using (var label = new Font("Microsoft YaHei UI", 17, GraphicsUnit.Pixel))
                using (var ink = new SolidBrush(Ink))
                using (var accent = new SolidBrush(Accent))
                using (var rule = new Pen(Rule))
                using (var format = StringFormat.GenericTypographic)
                {
                    canvas.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    canvas.Clear(Color.FromArgb(244, 246, 248));
                    canvas.FillRectangle(Brushes.White, 106, 0, 940, 800);
                    canvas.DrawString("轻境    /    静态阅读", label, accent, Left, 35, format);
                    canvas.DrawString(page, label, accent, 910, 35, format);
                    canvas.DrawLine(rule, Left, 77, Left + Width, 77);
                    using (var hostFormat = (StringFormat)format.Clone())
                    {
                        hostFormat.FormatFlags |= StringFormatFlags.NoWrap;
                        hostFormat.Trimming = StringTrimming.EllipsisCharacter;
                        canvas.DrawString(host, label, ink, new RectangleF(375, 35, 500, 34), hostFormat);
                    }
                    canvas.SetClip(new Rectangle(Left - 5, Top, Width + 10, Bottom - Top));
                    foreach (Line line in lines)
                    {
                        int top = Top + line.Y - offset;
                        if (top + 64 < Top) continue;
                        if (top >= Bottom) break;
                        canvas.DrawString(line.Value, fonts.For(line.Style),
                            line.Style == StaticText.Style.Heading ? accent : ink, Left, top, format);
                    }
                    canvas.ResetClip();
                    canvas.DrawLine(rule, Left, 750, Left + Width, 750);
                    canvas.DrawString(Truncated ? "已截断，部分内容未显示" : "只读文本", label, accent, Left, 762, format);
                    canvas.DrawString(Scrollable ? Position + "%" : "全文", label, accent, 915, 762, format);
                }
                return image;
            }
            catch { image.Dispose(); throw; }
        }
    }
}
