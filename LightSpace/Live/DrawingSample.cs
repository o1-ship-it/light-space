using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace LightSpace
{
    // A small normal WinForms program: a painted client, ordinary buttons, a
    // separately launched companion and same-title dialogs. No automation API.
    internal static class DrawingSample
    {
        private static readonly Color Ink = Color.FromArgb(27, 54, 68);
        private static readonly Color Accent = Color.FromArgb(13, 117, 98);
        private static readonly Color Cloud = Color.FromArgb(241, 246, 248);
        private static Font Face(float size, bool bold = false)
        {
            return new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        }

        private static Button AddButton(Form f, int x, int y, int w, string label, EventHandler action)
        {
            var b = new Button { Text = label, Bounds = new Rectangle(x, y, w, 40), FlatStyle = FlatStyle.Flat,
                BackColor = Accent, ForeColor = Color.White, UseVisualStyleBackColor = false, Font = Face(15, true) };
            b.FlatAppearance.BorderSize = 0;
            b.Click += action;
            f.Controls.Add(b);
            return b;
        }

        private static Label AddText(Form f, int x, int y, int w, string text, bool heading = false)
        {
            var label = new Label { Bounds = new Rectangle(x, y, w, 35), Text = text, UseMnemonic = false,
                Font = Face(heading ? 22 : 15, heading), ForeColor = Ink, TextAlign = ContentAlignment.MiddleLeft };
            f.Controls.Add(label);
            return label;
        }

        private static Form Window(string title, int width, int height)
        {
            return new Form { Text = title, BackColor = Cloud, AutoScaleMode = AutoScaleMode.None, Font = Face(15),
                StartPosition = FormStartPosition.Manual, Location = new Point(50, 50), ClientSize = new Size(width, height),
                MaximizeBox = false, MinimizeBox = false, FormBorderStyle = FormBorderStyle.FixedSingle };
        }

        private static Form Details(string tag)
        {
            var form = Window("轻境 · 详情", 520, 271);
            AddText(form, 28, 18, 455, tag, true);
            AddText(form, 28, 68, 450, "给这张卡片命名");
            var input = new TextBox { Text = "未命名", Bounds = new Rectangle(28, 106, 456, 38), Font = Face(18) };
            form.Controls.Add(input);
            var saved = AddText(form, 28, 148, 458, "修改只在本窗口有效");
            EventHandler confirm=delegate { saved.Text = "已确认 · " + input.Text; };
            form.Menu=new MainMenu(new[] {new MenuItem("卡片",new[] {
                new MenuItem("确认名称",confirm,Shortcut.CtrlS),
                new MenuItem("恢复默认名称",delegate { input.Text="未命名"; saved.Text="名称已重置"; })
            })});
            form.ClientSize=new Size(520,271);
            AddButton(form, 28, 201, 130, "确认名称", confirm);
            AddButton(form, 171, 201, 112, "关闭详情", delegate { form.Close(); });
            return form;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(string exe, StringBuilder args, IntPtr pa, IntPtr ta, bool inherit,
            int flags, IntPtr block, string directory, ref DesktopNative.Startup info, out DesktopNative.Child child);

        private static void StartCompanion(string desktop)
        {
            bool local = desktop.StartsWith(@"WinSta0\LightSpace_App_", StringComparison.OrdinalIgnoreCase);
            if (local) DesktopNative.VerifyDesktop(desktop.Split('\\')[1]);
            else PrivateStation.VerifyCurrent(desktop);
            var info = new DesktopNative.Startup { desktop = desktop, size = Marshal.SizeOf(typeof(DesktopNative.Startup)) };
            DesktopNative.Child child;
            string self = Application.ExecutablePath;
            string tail = local ? "details " + desktop.Substring(desktop.Length-32) : "private-details \"" + desktop + "\" " + ManagedFrames.Owner;
            var args = new StringBuilder("\"" + self + "\" " + tail);
            if (!CreateProcess(self, args, IntPtr.Zero, IntPtr.Zero, false, 0x08000000, IntPtr.Zero,
                AppDomain.CurrentDomain.BaseDirectory, ref info, out child)) throw new InvalidOperationException();
            DesktopNative.CloseHandle(child.process);
            DesktopNative.CloseHandle(child.thread);
        }

        internal static void Show(string desktop, bool companion)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (companion)
            {
                using (var details = Details("子进程 · 卡片 B")) Application.Run(details);
                return;
            }
            using (var f = Window("轻境 · 图形工作台", 844, 526))
            {
                AddText(f, 28, 19, 340, "节点布局练习", true);
                AddText(f, 28, 57, 790, "试试拖动、右键、双击和滚轮。打开详情可按键编辑名称，再到「切换窗口」查看总览。");
                var status = AddText(f, 28, 455, 352, "等待移动节点");
                var board = new Board(status) { Bounds = new Rectangle(28, 106, 788, 322) };
                f.Controls.Add(board);
                AddButton(f, 397, 454, 130, "打开详情 A", delegate { Details("本进程 · 卡片 A").Show(); });
                AddButton(f, 541, 454, 130, "打开详情 B", delegate
                {
                    try { StartCompanion(desktop); }
                    catch { status.Text = "未能打开独立详情"; }
                });
                AddButton(f, 685, 454, 130, "重置位置", delegate { board.ResetNodes(); });
                Application.Run(f);
            }
        }

        private sealed class Board : Control
        {
            private Point[] nodes;
            private int selected = -1;
            private bool doubleDown;
            private readonly Label status;
            internal Board(Label output)
            {
                status = output;
                BackColor = Color.White;
                DoubleBuffered = true;
                Font = Face(18, true);
                SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick,true);
                ResetNodes();
            }
            internal void ResetNodes()
            {
                nodes = new[] { new Point(133, 170), new Point(386, 90), new Point(650, 203) };
                selected = -1;
                status.Text = "等待移动节点";
                Invalidate();
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                using (var dots = new SolidBrush(Color.FromArgb(207, 221, 227)))
                    for (int y = 16; y < Height; y += 24)
                        for (int x = 16; x < Width; x += 24) g.FillRectangle(dots, x, y, 2, 2);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var edge = new Pen(Color.FromArgb(141, 178, 192), 3)) g.DrawLines(edge, nodes);
                for (int i = 0; i < nodes.Length; i++)
                {
                    var p = nodes[i];
                    var b = new Rectangle(p.X - 31, p.Y - 31, 62, 62);
                    using (var fill = new SolidBrush(i == selected ? Color.FromArgb(193, 92, 29) : i == 1 ? Ink : Accent))
                        g.FillEllipse(fill, b);
                    TextRenderer.DrawText(g, ((char)('A' + i)).ToString(), Font, b, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
            }
            protected override void OnMouseDown(MouseEventArgs e)
            {
                if(e.Button!=MouseButtons.Left) return;
                // Windows reports the second click on button-down. The final
                // button-up can carry a click count of one in WinForms.
                doubleDown=e.Clicks==2;
                selected = Array.FindIndex(nodes, p => Math.Pow(e.X-p.X,2) + Math.Pow(e.Y-p.Y,2) <= 31 * 31);
                status.Text = selected < 0 ? "请点选节点" : "已选中 " + (char)('A' + selected);
                Invalidate();
            }
            protected override void OnMouseMove(MouseEventArgs e)
            {
                if(e.Button==MouseButtons.None) status.Text="移动到    "+e.X+", "+e.Y;
            }
            protected override void OnMouseWheel(MouseEventArgs e)
            {
                status.Text=e.Delta>0 ? "向上滚动" : "向下滚动";
            }
            protected override void WndProc(ref Message m)
            {
                if (m.Msg==0x20e)
                {
                    status.Text=(short)(m.WParam.ToInt64()>>16)>0 ? "向右滚动" : "向左滚动";
                    return;
                }
                base.WndProc(ref m);
            }
            protected override void OnMouseUp(MouseEventArgs e)
            {
                if (e.Button==MouseButtons.Right) { status.Text="右键    "+e.X+", "+e.Y; return; }
                if (doubleDown) { doubleDown=false; status.Text="双击    "+e.X+", "+e.Y; return; }
                if (selected < 0) return;
                var p = new Point(Math.Max(32, Math.Min(Width - 32, e.X)), Math.Max(32, Math.Min(Height - 32, e.Y)));
                nodes[selected] = p;
                status.Text = "节点 " + (char)('A' + selected) + "   ·   " + p.X + ", " + p.Y;
                Invalidate();
            }
        }
    }
}
