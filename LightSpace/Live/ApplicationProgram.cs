using System;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace LightSpace
{
    // This worker has no program-launch command. The manager supplies its sibling's
    // PID during creation. Require our specific job-restricted, non-input desktop.
    internal static class ApplicationProgram
    {
        [DllImport("kernel32.dll")] private static extern uint SetErrorMode(uint value);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] private static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool member);
        [DllImport("kernel32.dll")] private static extern bool QueryInformationJobObject(IntPtr job, int kind, out uint value, int length, IntPtr used);

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length!=4 || args[0]!="serve") return Run(args);
            // Keep UI Automation on one non-UI MTA, separate from STA apps.
            int result=1;
            var worker=new Thread(()=>result=Run(args));
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
            worker.Join();
            return result;
        }

        private static int Run(string[] args)
        {
            try
            {
                SetErrorMode(0x8003);
                DesktopNative.SetProcessDPIAware();
                if ((args.Length == 3 && (args[0] == "private-sample" || args[0] == "private-drawing" || args[0] == "private-details")) ||
                    (args.Length == 5 && args[0] == "private-managed"))
                {
                    PrivateStation.VerifyCurrent(args[1]);
                    using (var me = WindowsIdentity.GetCurrent())
                        if (!AgentProgram.Standard(me.User) || !String.Equals(Environment.UserName, AgentIdentity.Name,
                            StringComparison.OrdinalIgnoreCase) || !InJob()) return 2;
                    uint owner;
                    if (!UInt32.TryParse(args[2],out owner) || owner == 0) return 2;
                    ManagedFrames.Enable(args[1],owner);
                    if (args[0] == "private-managed") return ApplicationJob.RunManaged(args[3],args[4]);
                    if (args[0] != "private-sample") DrawingSample.Show(args[1], args[0] == "private-details");
                    else Sample();
                    return 0;
                }
                Guid key;
                bool member;
                uint limits;
                if (args.Length < 2 || !Guid.TryParseExact(args[1], "N", out key) ||
                    !IsProcessInJob(GetCurrentProcess(), IntPtr.Zero, out member) || !member ||
                    !QueryInformationJobObject(IntPtr.Zero, 4, out limits, 4, IntPtr.Zero) || (limits & 0xdf) != 0xdf) return 2;
                string name = ApplicationChannel.Name(key);
                DesktopNative.VerifyDesktop(name);
                if (args.Length == 2 && args[0] == "sample") { Sample(); return 0; }
                if (args.Length == 2 && (args[0] == "drawing" || args[0] == "details"))
                { DrawingSample.Show(DesktopNative.LocalDesktopPath(name), args[0] == "details"); return 0; }
                uint manager, target;
                if (args.Length != 4 || args[0] != "serve" || !UInt32.TryParse(args[2], out manager) ||
                    !UInt32.TryParse(args[3], out target) || target == 0 || target == manager) return 3;
                using (var stream = new NamedPipeClientStream(".", ApplicationChannel.Pipe(key), PipeDirection.InOut,
                    PipeOptions.Asynchronous, TokenImpersonationLevel.Identification))
                {
                    using (var timer = new System.Threading.Timer(delegate { Environment.Exit(5); }, null, 8000, Timeout.Infinite))
                    {
                        stream.Connect(4500);
                        uint pid;
                        if (!DesktopNative.GetNamedPipeServerProcessId(stream.SafePipeHandle, out pid) ||
                            pid != manager || Wire.Read(stream, 64) != "LightSpace.App/2") return 4;
                    }
                    var packet = Wire.Decode(Wire.Read(stream,256));
                    AgentProtocol.Keys(packet,"canvas","locked");
                    using (var job = new ApplicationJob(name,target))
                    {
                        NativeSurface view;
                        try { view = new NativeSurface(name, job, AgentProtocol.Flag(packet["canvas"]), AgentProtocol.Flag(packet["locked"])); }
                        catch (Exception error) { LiveServer.Fail(stream, error, "window"); return 6; }
                        using (view) LiveServer.Serve(stream, view);
                    }
                }
                return 0;
            }
            catch { return 1; }
        }

        // A separate GUI process. The independent version opts into rendering
        // its own WinForms frames. Interaction uses normal control interfaces.
        private static bool InJob()
        {
            bool member;
            return IsProcessInJob(GetCurrentProcess(), IntPtr.Zero, out member) && member;
        }

        private static void Sample()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var ink = Color.FromArgb(27, 53, 51);
            var green = Color.FromArgb(14, 106, 83);
            using (var form = new Form { Text = "轻境 · 便笺排版实验", StartPosition = FormStartPosition.Manual,
                Location = new Point(30, 30), ClientSize = new Size(820, 492), FormBorderStyle = FormBorderStyle.FixedSingle,
                BackColor = Color.FromArgb(246, 248, 246), ForeColor = ink, AutoScaleMode = AutoScaleMode.None, MaximizeBox = false })
            {
                var title = new Label { Text = "便笺排版实验", Bounds = new Rectangle(42, 32, 720, 52),
                    Font = new Font("Microsoft YaHei UI", 22, FontStyle.Bold) };
                var hint = new Label { Text = "修改这行文字，再点击「生成预览」。本示例只在内存中运行。", Bounds = new Rectangle(44, 92, 740, 34),
                    Font = new Font("Microsoft YaHei UI", 12), ForeColor = Color.FromArgb(75, 102, 97) };
                var label = new Label { Text = "便笺内容", Bounds = new Rectangle(44, 146, 180, 28), Font = new Font("Microsoft YaHei UI", 11) };
                var edit = new TextBox { Text = "一段来自后台桌面的文字", Bounds = new Rectangle(45, 181, 538, 48), MaxLength = 2000,
                    Font = new Font("Microsoft YaHei UI", 16), ForeColor = ink, BorderStyle = BorderStyle.FixedSingle };
                var button = new Button { Text = "生成预览", Bounds = new Rectangle(605, 178, 165, 45), Font = new Font("Microsoft YaHei UI", 12),
                    BackColor = green, ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
                var output = new Label { Text = "等待生成预览", Bounds = new Rectangle(45, 254, 725, 194), BackColor = Color.FromArgb(224, 242, 235),
                    ForeColor = green, Font = new Font("Microsoft YaHei UI", 17, FontStyle.Bold), Padding = new Padding(25),
                    TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false };
                button.Click += delegate { output.Text = "「" + edit.Text + "」"; };
                form.Controls.AddRange(new Control[] { title, hint, label, edit, button, output });
                Application.Run(form);
            }
        }
    }
}
