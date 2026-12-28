using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace LightSpace
{
    // A standalone GUI executable for the custom-program path. It never
    // receives IPC or secrets and refuses to run outside our non-input desktop.
    internal sealed class FixtureControls : Form
    {
        private bool blank;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder value, int bytes, out int used);

        protected override void WndProc(ref Message m)
        {
            if (blank && (m.Msg == 0x317 || m.Msg == 0x318))
            {
                // Simulate a program that acknowledges WM_PRINT without painting.
                m.Result = new IntPtr(1);
                return;
            }
            base.WndProc(ref m);
        }

        private FixtureControls()
        {
            StartPosition = FormStartPosition.Manual;
            Location = new Point(50, 50);
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(640, 360);
            BackColor = Color.FromArgb(14, 110, 94);
            Text = "轻境测试样本";
            var label = new Label { Text = "普通文本", ForeColor = Color.White, Bounds = new Rectangle(45, 36, 320, 25) };
            var edit = new TextBox { Text = "sample", Bounds = new Rectangle(45, 66, 302, 30) };
            var masked = new TextBox { Text = "MASKED-SYNTHETIC", PasswordChar = '*', Bounds = new Rectangle(45, 110, 302, 30) };
            var go = new Button { Text = "生成预览", Bounds = new Rectangle(355, 64, 120, 30) };
            var skip = new Button { Text = "跳过绘制", Bounds = new Rectangle(355, 106, 120, 30) };
            var alternate = new Button { Text = "窗口更新", Bounds = new Rectangle(480, 106, 120, 30) };
            var refresh = new Button { Text = "延时刷新", Bounds = new Rectangle(480,64,120,30) };
            var result = new Label { Text = "等待测试", ForeColor = Color.White, Bounds = new Rectangle(45, 165, 380, 55) };
            go.Click += delegate { result.Text = "「" + edit.Text + "」"; BackColor = Color.FromArgb(160, 74, 36); };
            refresh.Click += delegate
            {
                var timer = new Timer { Interval = 1600 };
                timer.Tick += delegate
                {
                    timer.Stop();
                    timer.Dispose();
                    BackColor=Color.FromArgb(69,63,132);
                    result.Text="已自动刷新";
                    Refresh();
                };
                timer.Start();
            };
            alternate.Click += delegate
            {
                blank = true;
                Text = "轻境更新样本";
                BackColor = Color.FromArgb(49, 87, 151);
                Refresh();
            };
            skip.Click += delegate
            {
                // The compositor may use a current backing surface instead of
                // WM_PRINT. Make both paths unambiguously empty.
                blank = true;
                foreach (Control child in Controls) child.Visible = false;
                BackColor = Color.White;
                Text = "轻境空白样本";
                Refresh();
            };
            Controls.AddRange(new Control[] { label, edit, masked, go, skip, alternate, refresh, result });
        }

        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                DesktopNative.SetProcessDPIAware();
                var h = DesktopNative.GetThreadDesktop(DesktopNative.GetCurrentThreadId());
                int used;
                Guid key;
                var name = new StringBuilder(128);
                string prefix = "LightSpace_App_";
                if (args.Length != 0 || h == IntPtr.Zero || !GetUserObjectInformation(h, 2, name, name.Capacity * 2, out used)) return 2;
                if (!name.ToString().StartsWith(prefix,StringComparison.Ordinal)) prefix = "LightSpace_TestUI_";
                if (!name.ToString().StartsWith(prefix,StringComparison.Ordinal)) prefix = "LightSpace_";
                if (!name.ToString().StartsWith(prefix, StringComparison.Ordinal) ||
                    !Guid.TryParseExact(name.ToString().Substring(prefix.Length), "N", out key)) return 2;
                DesktopNative.VerifyDesktop(name.ToString());
                Application.EnableVisualStyles();
                using (var form = new FixtureControls()) Application.Run(form);
                return 0;
            }
            catch { return 1; }
        }
    }
}
