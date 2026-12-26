using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LightSpace
{
    internal sealed class FilesView : Surface
    {
        private readonly ManagerForm host;
        private readonly ListBox list;
        private readonly Label stats, current, note;
        private readonly TextBox preview;
        private readonly ActionButton add, export;
        private Workspace task;
        private string[] known;
        private int shown = -1, preferred = -1;
        private bool local, arranging;

        internal FilesView(ManagerForm manager)
        {
            host = manager;
            stats = Ui.TextLabel(this, "", 13, true, Ui.Accent);
            current = Ui.TextLabel(this, "", 14, true);
            list = this.Add(new ListBox { DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = Ui.U(39), ForeColor = Ui.Ink,
                Font = Ui.Face(14), BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false, AccessibleName = "任务文件" });
            list.DrawItem += DrawFile;
            list.SelectedIndexChanged += delegate
            {
                if (arranging) return;
                preferred = list.SelectedIndex;
                preview.Clear();
                current.Text = "";
                shown = -1;
                host.Sync();
            };
            preview = Ui.Input(this, true, true);
            preview.AccessibleName = "文本预览";
            preview.BackColor = Ui.Paper;
            preview.ShortcutsEnabled = true;
            note = Ui.TextLabel(this, "", 13, false, Ui.Muted);
            add = Ui.Button(this, "新建结果", delegate { NewFile(); }, Tone.Tint, Glyph.Plus);
            export = Ui.Button(this, "另存结果", delegate { Export(); }, Tone.Accent, Glyph.Save);
            Resize += delegate
            {
                int w = Ui.L(Width), h = Ui.L(Height), left = Math.Min(283, w * 37 / 100);
                stats.Place(0, 0, left, 27);
                current.Place(left + 16, 0, w - left - 16, 27);
                list.Place(0, 33, left, h - 89);
                preview.Place(left + 16, 33, w - left - 16, h - 89);
                note.Place(0, h - 40, w - 252, 40);
                add.Place(w - 234, h - 38, 111, 36);
                export.Place(w - 114, h - 38, 114, 36);
            };
        }

        private void DrawFile(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= list.Items.Count || task == null) return;
            var g = e.Graphics;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            bool output = e.Index >= task.Inputs.Length;
            using (var brush = new SolidBrush(selected ? Ui.Soft : Color.White)) g.FillRectangle(brush, e.Bounds);
            Ui.Draw(g, output ? "结果" : "输入", 12, true, output ? Ui.Accent : Ui.Muted,
                new Rectangle(e.Bounds.X + Ui.U(9), e.Bounds.Y, Ui.U(33), e.Bounds.Height));
            Ui.Draw(g, (string)list.Items[e.Index], 14, selected, selected ? Ui.Deep : Ui.Ink,
                new Rectangle(e.Bounds.X + Ui.U(46), e.Bounds.Y, e.Bounds.Width - Ui.U(52), e.Bounds.Height));
            if (selected && list.Focused) e.DrawFocusRectangle();
        }

        internal void Bind(Workspace value)
        {
            task = value;
            known = null;
            preferred = shown = -1;
            local = false;
            arranging = true;
            list.Items.Clear();
            arranging = false;
            current.Text = preview.Text = stats.Text = note.Text = "";
        }

        internal void Sync(Snapshot s, bool onScreen)
        {
            var t = task;
            if (t == null) return;
            if (t.Outputs != known)
            {
                known = t.Outputs;
                stats.Text = "输入 " + t.Inputs.Length + "  份    ·    结果 " + known.Length + "  份";
                arranging = true;
                list.BeginUpdate();
                list.Items.Clear();
                list.Items.AddRange(t.Inputs);
                list.Items.AddRange(known);
                if (preferred < 0 && list.Items.Count > 0) preferred = 0;
                list.SelectedIndex = preferred >= 0 && preferred < list.Items.Count ? preferred : -1;
                list.EndUpdate();
                arranging = false;
            }
            bool can = !s.Busy && !local && !s.Stopping && t.Valid;
            bool writable = (t.Available & Rights.Write) != 0;
            list.Enabled = can;
            add.Enabled = writable && can;
            export.Enabled = writable && can && shown >= t.Inputs.Length && shown == list.SelectedIndex;
            note.Set(!writable ? "只读模式。未开放临时结果区。" : export.Enabled ? "请先核对内容，再逐份另存。" :
                "选择一份结果后可以另存。");
            if (list.Items.Count == 0) current.Set("没有符合条件的输入文件");
            if (can && onScreen && preferred != shown && preferred >= 0 && preferred < list.Items.Count) ReadSelected(t);
        }

        private async void ReadSelected(Workspace expected)
        {
            int index = preferred;
            string name = (string)list.Items[index];
            bool output = index >= expected.Inputs.Length;
            local = true;
            string text = null;
            list.Enabled = false;
            try
            {
                await Task.Run(() => host.Controller.Local(expected, x => text = x.ReadFile(name, output), "本机查看文本"));
                if (IsDisposed || task != expected || preferred != index) return;
                preview.Text = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
                current.Text = name;
                shown = index;
            }
            catch (Exception ex)
            {
                if (task == expected && !IsDisposed)
                {
                    current.Text = "未能读取，请重新选择";
                    preferred = -1;
                    list.SelectedIndex = -1;
                    host.Report(ex.Message, true);
                }
            }
            finally
            {
                if (task == expected && !IsDisposed) { local = false; host.Sync(); }
            }
        }

        private async void NewFile()
        {
            var expected = task;
            if (expected == null) return;
            host.Controller.PauseIfConnected(expected);
            host.Sync();
            string name, text;
            using (var editor = new TaskDialog(SpaceKind.Files, expected))
            {
                if (editor.ShowDialog(host) != DialogResult.OK || task != expected) return;
                name = editor.Choices.NoteTitle;
                text = editor.Choices.NoteBody;
            }
            local = true;
            try
            {
                await Task.Run(() => host.Controller.Local(expected, x => x.WriteOutput(name, text), "本机创建待审阅结果"));
                if (IsDisposed || task != expected) return;
                preferred = expected.Inputs.Length + Array.IndexOf(expected.Outputs, name);
                known = null;
                host.Report("结果已暂存。请在停止任务前另存。");
            }
            catch (Exception ex) { host.Report(ex.Message, true); }
            finally { if (task == expected && !IsDisposed) { local = false; host.Sync(); } }
        }

        private async void Export()
        {
            var expected = task;
            if (expected == null || shown < expected.Inputs.Length || shown != list.SelectedIndex) return;
            string name = (string)list.Items[shown];
            string ext = Path.GetExtension(name).Substring(1).ToLowerInvariant();
            string path;
            using (var dialog = Saving.Dialog(name, ext))
            {
                if (dialog.ShowDialog(host) != DialogResult.OK || task != expected) return;
                path = dialog.FileName;
            }
            local = true;
            try
            {
                await Task.Run(() => host.Controller.Local(expected, x => x.Export(name, path), "本机另存审阅结果"));
                if (!IsDisposed && task == expected) host.Report("结果已另存到 " + path);
            }
            catch (Exception ex) { host.Report(ex.Message, true); }
            finally { if (task == expected && !IsDisposed) { local = false; host.Sync(); } }
        }
    }
}
