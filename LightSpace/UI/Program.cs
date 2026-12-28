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
        private static void Main(string[] args)
        {
            bool waiting = args.Length == 1 && args[0] == "--request";
            if (args.Length!=0 && !waiting) return;
            Ui.Start();
            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                using (var identity = WindowsIdentity.GetCurrent())
                    if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                    {
                        if (waiting) return;
                        MessageBox.Show("轻境只以普通用户权限运行。请关闭管理员启动方式后重试。", "轻境",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                bool first;
                using (var singleton = new Mutex(true, @"Local\" + LocalPipe.Name + "-manager", out first))
                {
                    if (!first)
                    {
                        if (waiting) return;
                        MessageBox.Show("这份轻境已在运行。如果窗口隐藏，请双击托盘中的轻境图标。", "轻境", MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
                        return;
                    }
                    using (var owner = new Coordinator())
                    using (var server = new AccessServer(owner))
                    using (var form = new ManagerForm(owner, server))
                    {
                        if (waiting) form.WaitForApproval();
                        else Application.Run(form);
                    }
                }
            }
            catch (Exception ex)
            {
                if (waiting) return;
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
                "从 Codex 对话申请",
                "告诉 Codex 用 light_space 在后台完成任务。助手可用 prepare=true 申请。",
                "若轻境未打开，请双击托盘图标，选择目标，再核对连接码和权限并批准。",
                "",
                "三种使用方式",
                "独立账户优先。后台应用默认由 LightSpaceAgent 启动，后台浏览器选择 Firefox。不可用时不会自动换账户。",
                "同账户后台。手动启动应用时取消勾选独立账户，浏览器选择 Chrome 或 Edge。程序拥有你的文件和网络权限。",
                "按名称申请同账户启动时，先核对路径，再勾选「本次用我的账户」并批准。应用库只保存记录，不授予权限。",
                "已有窗口共享。选择「窗口观察」，按编号核对目标。共享会沿用当前账户，程序在前台时不操作控件。停止共享不会关闭原程序。",
                "",
                "组合使用后台浏览器与应用",
                "左侧「浏览器＋应用」依次选择两项。也可以先开一项，再在左侧加开另一项。",
                "分别核对浏览器和应用的授权。切换显示不会停止后台任务。暂停和停止只影响当前项。",
                "示例指令见 Guide.html。若允许把网页内容填进应用，请明确说明允许传递哪些内容。",
                "",
                "先试独立账户的后台应用",
                "选「图形工作台」，保留独立账户，勾选「允许画面操作（点击、拖动、滚动）」。启动后先点「兼容检查」。",
                "点「画面操作」，把 A 拖到右侧，再点「执行一次」。检查坐标和画面是否同时变化。",
                "通过「操作控件」分别打开详情 A 和 B，在「窗口总览」按编号和进程区分同名窗口。",
                "在子进程卡片 B 中，用「按键」全选并替换名称。点「菜单」确认名称，再读回实际结果。",
                "没有可靠截图时可查看「操作控件」的位置示意。指针、按键和菜单分别授权。",
                "手选程序只适合可信软件。独立账户仍可使用网络和部分文件，当前账户具有你的文件权限。",
                "兼容选项和可复制的 Codex 联调指令见同目录的 Guide.html 和 Applications.md。",
                "",
                "用独立账户运行代码和处理报告",
                "在工作台打开「实验室」，选择 Python，先不选材料。点「运行」，示例的平均延迟应为 13.0 ms。",
                "点「整理 Ping」可试算模拟实验数据。「写报告」可生成 PDF、Word、Excel 或 PowerPoint。",
                "先在「待保存」核对正文，再另存新文件。停止或到期会清空暂存结果。",
                "程序可以联网并访问部分公共文件。只运行可信代码，助手提交的每份程序都要另行审核。",
                "仅处理文档时选择「仅处理文档」。完整示例和限制见同目录的 Lab.md。",
                "",
                "试用独立账户的浏览器",
                "在工作台选择「后台浏览器」，保留 Firefox，网址留空。启动后核对顶部的独立账户标记。",
                "打开「操作控件」，把搜索框替换为「杭州」。再次打开控件列表并调用「查找」，应只剩一本书。",
                "这会启动真正的浏览器。使用新配置，不带入你平常的登录信息和扩展。联网时只填写你信任的站点。",
                "Chrome、Edge 使用当前账户。「后台应用」优先用独立账户，请先试图形工作台。",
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
                "批准后用 get_workspace_status 获取临时任务标识。每项任务只接入一个助手。",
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
