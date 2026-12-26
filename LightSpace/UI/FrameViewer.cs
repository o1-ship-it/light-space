using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace LightSpace
{
    // Open only from a local click. For live tasks reuse the workbench preview.
    // No second timer, capture or MCP grant. Save the exact displayed PNG.
    internal sealed class FrameViewer : Form
    {
        private readonly Panel viewport;
        private readonly PictureBox image;
        private Bitmap bitmap;
        private readonly Label note, hint;
        private readonly ActionButton fit, original, save, end, pause;
        private readonly CheckBox observe;
        private bool actual, syncing;
        internal Frame Displayed { get; private set; }

        internal FrameViewer(ManagerForm host, Frame frame, bool isAgent, Action<bool> follow)
        {
            AutoScaleMode = AutoScaleMode.None;
            Font = Ui.Face(14);
            string identity = isAgent ? "独立账户  ·  LightSpaceAgent" : "当前账户";
            Text = "查看画面  ·  " + identity + "  ·  轻境";
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = false;
            ShowIcon = false;
            BackColor = Ui.Paper;
            var area = Screen.PrimaryScreen.WorkingArea;
            MinimumSize = SizeFromClientSize(Ui.Size(670, 345));
            ClientSize = new Size(Math.Max(Ui.U(670), Math.Min(area.Width - Ui.U(75), Math.Max(Ui.U(915), frame.Width + 24))),
                Math.Max(Ui.U(345), Math.Min(area.Height - Ui.U(95), Math.Max(Ui.U(540), frame.Height + Ui.U(follow == null ? 82 : 132)))));
            note = Ui.TextLabel(this, "", 14, true);
            fit = Ui.Button(this, "适合窗口", delegate { actual = false; Arrange(); }, Tone.Tint);
            original = Ui.Button(this, "实际大小", delegate { actual = true; Arrange(); }, Tone.Normal);
            save = Ui.Button(this, "保存图片", delegate
            {
                var current = Displayed;
                if (current != null) host.SaveData(this, "轻境画面", "png", current.Png);
            }, Tone.Accent, Glyph.Save);
            end = Ui.Button(this, "立即停止", delegate { host.EndTask(); }, Tone.Danger, Glyph.Stop);
            viewport = this.Add(new Panel { BackColor = Ui.Hex(0xe1e8ec), AutoScroll = true });
            image = viewport.Add(new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "放大查看本帧" });
            if (follow != null)
            {
                observe = Ui.Check(this, "每 2 秒观察");
                observe.CheckedChanged += delegate { if (!syncing) follow(observe.Checked); };
                hint = Ui.TextLabel(this, "", 13, false, Ui.Muted);
                pause = Ui.Button(this, "暂停助手", delegate { host.TogglePause(); }, Tone.Normal, Glyph.Pause);
            }
            Resize += delegate { Arrange(); };
            ShowFrame(frame);
        }

        private void ShowFrame(Frame frame)
        {
            if (frame == Displayed) return;
            Bitmap next = null;
            if (frame != null)
                using (var stream = new MemoryStream(frame.Png, false))
                using (var source = new Bitmap(stream)) next = new Bitmap(source);
            var old = bitmap;
            bool layout = old == null || next == null || old.Size != next.Size;
            Displayed = frame;
            bitmap = next;
            image.Image = next;
            if (old != null) old.Dispose();
            save.Enabled = frame != null;
            if (layout) Arrange();
            Stamp();
        }

        private void Stamp()
        {
            var frame = Displayed;
            note.Set(frame == null ? (observe != null && observe.Checked && observe.Enabled ? "等待新画面…" : "暂无可保存的画面") :
                frame.Width + " × " + frame.Height + "  ·  " +
                frame.At.ToLocalTime().ToString("HH:mm:ss") + (observe != null && observe.Checked ? "" : " 快照"));
        }

        internal void Sync(Frame latest, bool watching, bool active, bool paused, bool unavailable)
        {
            if (observe == null || IsDisposed) return;
            syncing = true;
            try
            {
                if (unavailable || observe.Checked && latest == null) ShowFrame(null);
                else if (watching && active) ShowFrame(latest);
                observe.Checked = watching;
                observe.Enabled = pause.Enabled = !unavailable;
                pause.Symbol = paused ? Glyph.Play : Glyph.Pause;
                pause.Set(paused ? "恢复助手" : "暂停助手");
                hint.Set(unavailable ? "任务已停止或窗口不可用。" : !watching ?
                    (Displayed == null ? "请回到工作台检查取图状态。" : "画面已定格。勾选观察可跟随工作台更新。") :
                    active ? "与工作台同步。保存图片会保留当前这一帧。" : "工作台暂不可见，已暂停预览更新。");
                Stamp();
            }
            finally { syncing = false; }
        }

        private void Arrange()
        {
            if (WindowState == FormWindowState.Minimized) return;
            int w = Ui.L(ClientSize.Width), h = Ui.L(ClientSize.Height);
            note.Place(15, 12, w - 475, 36);
            fit.Place(w - 453, 12, 92, 36);
            original.Place(w - 354, 12, 92, 36);
            save.Place(w - 250, 12, 113, 36);
            end.Place(w - 130, 12, 115, 36);
            original.Style = actual ? Tone.Tint : Tone.Normal;
            fit.Style = actual ? Tone.Normal : Tone.Tint;
            original.Invalidate();
            fit.Invalidate();
            viewport.Place(12, 61, w - 24, h - (observe == null ? 73 : 118));
            if (observe != null)
            {
                observe.Place(16, h - 47, 121, 36);
                hint.Place(147, h - 47, w - 287, 36);
                pause.Place(w - 130, h - 47, 115, 36);
            }
            viewport.AutoScrollPosition = Point.Empty;
            viewport.AutoScroll = actual;
            if (actual && bitmap != null)
            {
                image.SizeMode = PictureBoxSizeMode.Normal;
                image.Size = bitmap.Size;
                image.Location = new Point(Math.Max(0, (viewport.ClientSize.Width - bitmap.Width) / 2),
                    Math.Max(0, (viewport.ClientSize.Height - bitmap.Height) / 2));
            }
            else
            {
                image.SizeMode = PictureBoxSizeMode.Zoom;
                image.Bounds = viewport.ClientRectangle;
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed && bitmap != null)
            {
                image.Image = null;
                bitmap.Dispose();
                bitmap = null;
                Displayed = null;
            }
            base.Dispose(disposing);
        }
    }
}
