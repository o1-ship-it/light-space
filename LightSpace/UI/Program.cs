using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Security.Principal;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("轻境 LightSpace")]

namespace LightSpace
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Ui.Start();
            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                using (var identity = WindowsIdentity.GetCurrent())
                    if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                    {
                        MessageBox.Show("轻境只以普通用户权限运行。请关闭管理员启动方式后重试。", "轻境",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                bool first;
                using (var singleton = new Mutex(true, @"Local\" + LocalPipe.Name + "-manager", out first))
                {
                    if (!first)
                    {
                        MessageBox.Show("这份轻境已在运行。如果窗口隐藏，请双击托盘中的轻境图标。", "轻境", MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
                        return;
                    }
                    using (var owner = new Coordinator())
                    using (var server = new AccessServer(owner))
                    using (var form = new ManagerForm(owner, server))
                        Application.Run(form);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("轻境运行未完成。\r\n" + ex.Message, "轻境", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { Ui.Release(); }
        }
    }

    internal sealed class ResultDialog : Sheet
    {
        internal ResultDialog(Answer answer)
            : base("助手收到的内容", answer.Summary, "关闭", 825, 612)
        {
            Dismiss.Visible = false;
            CancelButton = Apply;
            if (answer.Picture != null)
            {
                var picture = this.Add(new Canvas());
                picture.Place(24, 92, W - 48, H - 167);
                picture.UpdateImage(answer.Picture, null);
            }
            else
            {
                var text = Ui.Input(this, true, true);
                text.ShortcutsEnabled = true;
                text.Place(24, 92, W - 48, H - 167);
                text.Text = (answer.Text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
                text.Select(0, 0);
            }
        }
    }

    internal sealed class HelpDialog : Sheet
    {
        internal HelpDialog() : base("使用说明", "轻境 LightSpace    ·    本地验收版    ·    Windows x64", "知道了", 705, 600)
        {
            Dismiss.Visible = false;
            CancelButton = Apply;
            var body = Ui.Input(this, true, true);
            body.BackColor = Ui.Paper;
            body.BorderStyle = BorderStyle.None;
            body.ShortcutsEnabled = true;
            body.AccessibleName = "试用与 MCP 说明";
            body.Place(24, 92, W - 48, H - 173);
            string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "LightSpace.Mcp.exe");
            body.Text = String.Join("\r\n", new[] {
                "先试独立账户的浏览器",
                "在工作台选择「后台浏览器」，保留 Firefox，网址留空。启动后核对顶部的独立账户标记。",
                "打开「操作控件」，把搜索框替换为「杭州」。再次打开控件列表并调用「查找」，应只剩一本书。",
                "这会启动真正的浏览器。使用新配置，不带入你平常的登录信息和扩展。联网时只填写你信任的站点。",
                "Chrome、Edge 和「后台应用」使用当前账户。后者只支持部分经典程序，请先用内置示例。",
                "控件操作可能提交数据。只让助手看一眼时，仅授权一张画面即可。",
                "",
                "也可以试用当前账户的便笺",
                "1. 在工作台点「快速体验」，使用当前账户查看示例便笺。它只保留三分钟。",
                "2. 进入「连接授权」，在本机体验助手区域点「发起申请」。",
                "3. 核对上下两处连接码。只勾选「获取画面」和「仅限一张」，点「批准授权」。",
                "4. 连续点两次「试取一帧」。首张可以查看，第二次应被拒绝。",
                "5. 可另行授权读、写。试改便笺会用示例覆盖本次临时内容。",
                "",
                "选择执行账户",
                "绑定后，新建便笺、文件或阅读任务默认勾选「使用独立账户 LightSpaceAgent」。",
                "首次使用时，请手动打开同目录的「轻境账户.exe」完成设置。轻境管理器始终以普通权限运行。",
                "返回任务设置，点「重新检查」。如已配置但仍不可用，请核对当前账户和本机设置。",
                "启动后，在任务名称旁核对执行账户。独立账户核验失败时不会改用当前账户。",
                "未勾选时沿用当前账户，文件执行器使用受限令牌。窗口观察始终由当前账户执行。",
                "独立账户的便笺画面来自便笺画布。文件任务只导入文本快照，新结果先暂存，由你在当前账户另存。",
                "「资料阅读」在独立账户下使用内置阅读器，可离线试读或提取指定公开 HTTPS 网页的静态正文。",
                "仅在你为本次任务勾选后，独立账户才会使用系统已有的本机代理。不提供登录凭据。",
                "「资料阅读」不执行网页脚本。需要网页交互时请选择「后台浏览器」。",
                "",
                "连接你自己的 MCP 客户端",
                "在支持 stdio 的 MCP 客户端中添加独立服务 light_space。可复制以下两行。",
                "程序    " + exe,
                "参数    mcp",
                "让助手用 light_space 推送申请。核对执行账户、连接码、权限和时长，确认后批准。",
                "只接受独立账户时，让助手申请时传 require_agent=true。若任务使用当前账户，轻境会拒绝申请。",
                "批准后用 get_workspace_status 获取临时任务标识。一次只接入一个助手。",
                "独立账户任务的 executionIdentity 应为 light_space_agent，当前账户为 current_user。",
                "后台浏览器和应用的读取、操作、截图分别授权。撤销读取也会撤销依赖它的操作权限。",
                "每次填写或调用前都应重新读取控件，使用本次读取返回的编号。",
                "本机体验助手也会占用此连接。接入外部客户端前请先撤销体验连接。",
                "",
                "暂停、停止和权限边界",
                "暂停会拒绝助手的新操作，本机可以继续查看或编辑。已开始的操作可能完成。",
                "授权到期或撤销连接只断开助手。任务到期、立即停止或退出会结束任务并清空临时结果。",
                "已交付给助手的数据无法收回。请先另存需要的画面、便笺和文件结果。",
                "窗口画面可能包含文字。请预览后再授权，同一窗口内的内容仍可能变化。",
                "标准账户仍可访问 Windows 已为它开放的资源，例如允许普通用户读取的公共文件。",
                "这些授权仅约束经由轻境的请求。其他 MCP、终端和独立轻截图仍按原权限运行。",
                "请勿在有其他高权限工具的助手会话中，把此功能当成全系统隔离。",
                "",
                "更多细节和复验步骤见同目录下的 README.md。"
            });
            body.Select(0, 0);
            ActiveControl = Apply;
        }
    }
}
