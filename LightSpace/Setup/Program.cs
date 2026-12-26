using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("轻境专用账户设置")]

namespace LightSpace
{
    internal static class AccountProgram
    {
        private const string Title = "轻境  ·  本地账户设置";
        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length != 0) return 2;
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            try
            {
                if (AgentIdentity.Lookup() == null && !Directory.Exists(AgentIdentity.Root))
                {
                    if (!Confirm("为轻境创建本机标准账户 LightSpaceAgent？\n\n" +
                        "只加入本机普通用户组，用于后台任务。账户可能出现在登录界面。\n" +
                        "随机凭据由当前 Windows 用户的 DPAPI 加密保管，无需输入密码。\n" +
                        "设置记录存放在 " + AgentIdentity.Root + "。\n\n" +
                        "不会开启远程桌面、安装服务或修改系统安全策略。\n" +
                        "以后可在停止所有轻境任务后再次打开本工具移除专用账户。")) return 0;
                    AccountSetup.Create();
                    MessageBox.Show("已创建 LightSpaceAgent，已验证标准用户组和独立登录令牌。\n" +
                        "请关闭此窗口，使用普通权限打开新版轻境。", Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }
                AgentIdentity current;
                using (var lease = AgentIdentity.OpenBinding(true)) current = AgentIdentity.ReadBinding(lease, false);
                if (!Confirm("专用标准账户 LightSpaceAgent 已配置，不需要重复创建。\n\n" +
                    "保留账户并使用轻境，请选「否」。\n\n" +
                    "仅在已退出所有轻境任务且不再使用该账户时移除。\n" +
                    "移除将删除本机专用账户及绑定记录，无法还原原账户标识。\n" +
                    "不会删除 Windows 用户配置文件或工作文档。\n\n" +
                    "确定进入移除流程？")) return 0;
                if (!Confirm("最后确认。永久删除本次设置创建的 LightSpaceAgent 标准账户？")) return 0;
                AccountSetup.Remove(current);
                MessageBox.Show("已移除专用账户和绑定记录。", Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            catch (Exception ex)
            {
                var native = ex as Win32Exception;
                string cause = native != null ? "Windows 错误码 " + native.NativeErrorCode : ex is InvalidOperationException
                    ? ex.Message : "无法核对操作权限或受保护的账户记录。";
                MessageBox.Show("账户设置未完成。\n" + cause + "\n\n不要覆盖现有账户或关闭安全设置。", Title,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
        }

        private static bool Confirm(string text)
        {
            return MessageBox.Show(text, Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }
    }
}
