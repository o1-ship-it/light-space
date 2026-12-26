using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Windows.Forms;

namespace LightSpace
{
    // This form lives entirely on the new desktop. No shell, HTML, file, or link actions.
    internal sealed class NoteForm : Form
    {
        private readonly Font label = new Font("Microsoft YaHei UI", 17, FontStyle.Bold, GraphicsUnit.Pixel);
        private readonly Font title = new Font("Microsoft YaHei UI", 32, FontStyle.Bold, GraphicsUnit.Pixel);
        private readonly Font body = new Font("Microsoft YaHei UI", 23, FontStyle.Regular, GraphicsUnit.Pixel);
        private readonly Font small = new Font("Microsoft YaHei UI", 16, FontStyle.Regular, GraphicsUnit.Pixel);
        private readonly Bitmap surface = new Bitmap(DesktopNative.Width, DesktopNative.Height, PixelFormat.Format32bppRgb);
        private readonly List<string> pages = new List<string>();
        private string heading, time;
        private RectangleF bodyArea;
        internal int Page { get; private set; }
        internal int PageCount { get { return pages.Count; } }
        internal byte[] Digest { get; private set; }

        internal NoteForm()
        {
            Text = "轻境便笺";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(0, 0, DesktopNative.Width, DesktopNative.Height);
            SetStyle(ControlStyles.UserPaint | ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint, true);
            UpdateNote("空白便笺", "在轻境中编辑便笺，或授权智能体写入内容。");
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.DrawImageUnscaled(surface, 0, 0);
        }

        // The private non-visible station has no dependable screen DC. Return
        // the exact buffer painted by this form, on its own message thread.
        internal byte[] CopySurface()
        {
            if (!IsHandleCreated || IsDisposed || InvokeRequired)
                throw new InvalidOperationException("便笺画布已关闭。");
            return DesktopNative.ReadPixels(surface);
        }

        internal void UpdateNote(string value, string text)
        {
            DesktopNative.ValidateNote(value, text);
            heading = String.IsNullOrWhiteSpace(value) ? "无标题" : value;
            time = DateTime.Now.ToString("yyyy / MM / dd     HH:mm", CultureInfo.InvariantCulture);
            text = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\u2028', '\n')
                       .Replace('\u2029', '\n').Replace("\t", "    ");
            pages.Clear();
            using (var g = Graphics.FromImage(surface))
            using (var format = TextLayout())
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                float headingHeight = g.MeasureString(heading, title, 840, format).Height;
                bodyArea = new RectangleF(60, 118 + headingHeight, 840, 396 - headingHeight);
                while (text.Length > 0)
                {
                    int fit, lines;
                    g.MeasureString(text, body, bodyArea.Size, format, out fit, out lines);
                    if (fit > 0 && fit < text.Length && Char.IsHighSurrogate(text[fit - 1])) fit--;
                    if (fit < 1) throw new InvalidOperationException("便笺无法完成分页。");
                    pages.Add(text.Substring(0, fit));
                    text = text.Substring(fit);
                }
            }
            if (pages.Count == 0) pages.Add("");
            ShowPage(1);
        }

        private static StringFormat TextLayout()
        {
            var format = new StringFormat(StringFormat.GenericTypographic);
            format.FormatFlags |= StringFormatFlags.LineLimit;
            format.Trimming = StringTrimming.None;
            return format;
        }

        internal void ShowPage(int page)
        {
            if (page < 1 || page > PageCount) throw new ArgumentOutOfRangeException("page");
            Page = page;
            using (var g = Graphics.FromImage(surface))
            using (var headingInk = new SolidBrush(Color.FromArgb(26, 42, 58)))
            using (var bodyInk = new SolidBrush(Color.FromArgb(49, 64, 80)))
            using (var muted = new SolidBrush(Color.FromArgb(92, 109, 127)))
            using (var accent = new SolidBrush(Color.FromArgb(43, 95, 197)))
            using (var rule = new Pen(Color.FromArgb(226, 232, 240)))
            using (var format = TextLayout())
            using (var right = new StringFormat { Alignment = StringAlignment.Far })
            {
                g.Clear(Color.FromArgb(253, 254, 255));
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillRectangle(accent, 0, 0, 8, DesktopNative.Height);
                g.FillEllipse(accent, 60, 39, 13, 13);
                g.DrawString("轻境便笺", label, accent, 82, 33);
                g.DrawString(time, small, muted, 900, 34, right);
                g.DrawString(heading, title, headingInk, new RectangleF(60, 96, 840, bodyArea.Top - 96), format);
                g.DrawString(pages[Page - 1], body, bodyInk, bodyArea, format);
                g.DrawLine(rule, 60, 532, 900, 532);
                g.DrawString(String.Format("第 {0} 页，共 {1} 页", Page, PageCount), small, muted, 900, 550, right);
            }
            Digest = DesktopNative.Digest(surface);
            if (IsHandleCreated) Refresh();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                surface.Dispose();
                label.Dispose();
                title.Dispose();
                body.Dispose();
                small.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
