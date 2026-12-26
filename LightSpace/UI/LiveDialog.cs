using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // The only place where new sites and external executables can be selected.
    internal sealed class LiveDialog : Sheet
    {
        private readonly bool browser;
        private readonly ComboBox choice, duration;
        private readonly Label status, note;
        private readonly TextBox sites, path;
        private readonly ActionButton browse;
        private readonly CheckBox proxy, trust;
        internal Options Choices { get; private set; }

        internal LiveDialog(bool web) : base(web ? "后台浏览器" : "后台应用",
            web ? "使用全新临时配置。网页会运行脚本，操作按钮可能提交数据。请勿输入密码或私密信息。"
            : "在当前账户的独立桌面启动一个新窗口。仅支持部分经典程序，已有窗口不会被接管。",
            "启动任务", 652, 518)
        {
            browser = web;
            Ui.TextLabel(this, web ? "浏览器与运行身份" : "选择程序", 14, true).Place(24, 94, W - 218, 24);
            Ui.TextLabel(this, "任务时长", 14, true).Place(W - 158, 94, 132, 24);
            choice = web ? Ui.Combo(this, "Firefox    ·    独立账户 LightSpaceAgent", "Google Chrome    ·    当前账户", "Microsoft Edge    ·    当前账户") :
                Ui.Combo(this, "便笺排版实验    ·    试写、生成预览", "字符映射表    ·    Windows", "字体查看器    ·    只读示例", "自行选择本机程序    ·    实验功能");
            choice.AccessibleName = web ? "浏览器与运行身份" : "选择程序";
            // Keep the independent account first, even when it is unavailable.
            // An operator must choose current-user compatibility explicitly.
            choice.Place(24, 122, W - 199, 32);
            duration = Ui.Combo(this, "5 分钟", "15 分钟", "30 分钟", "60 分钟");
            duration.AccessibleName = "任务时长";
            duration.SelectedIndex = 1;
            duration.Place(W - 158, 122, 134, 32);
            status = Ui.TextLabel(this, "", 13, false, Ui.Muted);
            status.Place(24, 155, W - 48, 40);
            if (web)
            {
                Ui.TextLabel(this, "起始网页    ·    每行一个 HTTPS 地址，留空体验「城市书架」", 14, true).Place(24, 197, W - 48, 26);
                sites = Ui.Input(this, true);
                sites.AccessibleName = "本次允许的站点";
                sites.MaxLength = 16400;
                sites.Place(24, 227, W - 48, H - 227 - 156);
                proxy = Ui.Check(this, "仅本次使用已配置的本机 HTTP 代理（无需登录）");
                proxy.Place(24, H - 152, W - 48, 30);
                sites.TextChanged += delegate { UpdateChoice(); };
            }
            else
            {
                Ui.TextLabel(this, "启动范围", 14, true).Place(24, 197, W - 48, 26);
                path = Ui.Input(this, false, true);
                path.AccessibleName = "本机程序路径";
                path.Place(24, 227, W - 170, 31);
                browse = Ui.Button(this, "选择程序", delegate
                {
                    using (var dialog = new OpenFileDialog { Title = "选择可信的经典 Windows 程序", Filter = "Windows 程序 (*.exe)|*.exe",
                        CheckFileExists = true, Multiselect = false, RestoreDirectory = true, DereferenceLinks = false })
                    {
                        if (dialog.ShowDialog(this) != DialogResult.OK) return;
                        path.Text = dialog.FileName;
                        trust.Checked = false;
                        UpdateChoice();
                    }
                }, Tone.Normal, Glyph.Folder);
                browse.Place(W - 136, 225, 112, 34);
                trust = Ui.Check(this, "我信任所选程序，了解它仍可访问当前账户的文件和网络。");
                trust.Place(24, 259, W - 48, 28);
                trust.CheckedChanged += delegate { UpdateChoice(); };
            }
            note = Ui.TextLabel(this, "", 13, false, Ui.Muted);
            note.Place(24, H - 122, W - 48, 54);
            choice.SelectedIndexChanged += delegate
            {
                if (trust != null) { trust.Checked = false; path.Text = ""; }
                UpdateChoice();
            };
            UpdateChoice();
        }

        private static bool HasFirefox()
        {
            try { return File.Exists(FirefoxTransport.Installed); }
            catch { return false; }
        }

        private void UpdateChoice()
        {
            Feedback.Text = "";
            Apply.Enabled = true;
            if (browser)
            {
                bool independent = choice.SelectedIndex == 0;
                status.ForeColor = independent ? Ui.Deep : Ui.Amber;
                status.Set(independent ? "使用专用标准账户与任务内的本机调试端口。其他 Codex 工具仍保留原权限。"
                    : "只分开浏览器配置和窗口。此浏览器仍拥有当前用户权限，并且不会加载日常扩展。");
                proxy.Enabled = !String.IsNullOrWhiteSpace(sites.Text);
                if (!proxy.Enabled) proxy.Checked = false;
                note.Set(proxy.Enabled ? "最多 8 个网址，放行这些主机名下的 HTTPS 请求。跨站资源可能被拦截。只有信任代理时才勾选。"
                    : "离线示例无需网站。可在「操作控件」中试填文字、调用按钮，或让 Codex 在授权后操作。");
                if (independent && (!AgentIdentity.IsReady || !HasFirefox()))
                {
                    Apply.Enabled = false;
                    Feedback.Text = !AgentIdentity.IsReady ? "请先配置独立账户，或手动选择其他浏览器。" : "未找到 Firefox。可手动选择其他浏览器。";
                }
            }
            else
            {
                bool custom = choice.SelectedIndex == 3;
                status.ForeColor = custom ? Ui.Amber : Ui.Muted;
                status.Set(custom ? "只选可信的单进程图形程序。程序本身可能打开外部内容，或把请求交给已有实例。"
                    : "单独启动一个后台窗口。轻境使用窗口接口，不移动鼠标、不模拟键盘。");
                browse.Enabled = trust.Visible = custom;
                if (!custom) path.Text = new[] { "轻境自带的独立测试程序", "charmap.exe", "fontview.exe    ·    Arial" }[choice.SelectedIndex];
                Apply.Enabled = !custom || trust.Checked && path.Text.Length > 0;
                note.Set(custom ? "不传启动参数。仅操作本次主窗口中的标准控件。停止时程序会被终止，请勿打开重要文档。"
                    : choice.SelectedIndex == 2 ? "本例只能查看字体样张。不会调用安装或打印。" : "可先试填一行文字，再调用按钮。只授权查看画面时，助手无法操作控件。");
            }
        }

        protected override void Commit()
        {
            try
            {
                if (!Apply.Enabled) return;
                var data = new Options { Kind = browser ? SpaceKind.Browser : SpaceKind.Application,
                    Minutes = new[] { 5, 15, 30, 60 }[duration.SelectedIndex] };
                if (browser)
                {
                    data.Engine = new[] { "firefox", "chrome", "edge" }[choice.SelectedIndex];
                    data.UseAgent = data.Engine == "firefox";
                    if (data.UseAgent && !AgentIdentity.IsReady) throw new InvalidOperationException("未配置专用账户。");
                    string exe = data.UseAgent ? FirefoxTransport.Installed :
                        data.Engine == "chrome" ? EdgeProcess.ChromeExecutable : EdgeProcess.Executable;
                    if (!File.Exists(exe)) throw new LiveFailure("launch");
                    data.Pages = sites.Lines.Select(line => line.Trim()).Where(line => line.Length != 0).ToArray();
                    if (data.Pages.Length > 8) throw new ArgumentException("每次最多 8 个网址。");
                    foreach (var url in data.Pages) BrowserTask.Validate(url);
                    data.ShareLocalProxy = proxy.Checked && data.Pages.Length != 0;
                }
                else
                {
                    if (choice.SelectedIndex == 3 && !trust.Checked) return;
                    data.Program = choice.SelectedIndex == 3 ? ApplicationChannel.CheckProgram(path.Text) :
                        new[] { ApplicationChannel.Demo, ApplicationChannel.CharacterMap, ApplicationChannel.FontSample }[choice.SelectedIndex];
                }
                Choices = data;
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex) { Feedback.Text = ex.Message; }
        }
    }

    internal sealed class ControlDialog : Sheet
    {
        private readonly ListBox list;
        private readonly TextBox input;
        private readonly Label label;
        private readonly Map[] items;
        internal string Id, Action, Value;

        internal ControlDialog(Map snapshot) : base("操作控件",
            "只操作本次任务里列出的控件。每次操作后请核对画面。网页和应用中的文字均来自目标程序。",
            "执行一次", 632, 492)
        {
            list = this.Add(new ListBox { IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle,
                Font = Ui.Face(14), ItemHeight = Ui.U(24), HorizontalScrollbar = true });
            list.AccessibleName = "可用控件";
            list.Place(24, 100, W - 48, H - 313);
            items = ((object[])snapshot["controls"]).Cast<Map>().ToArray();
            foreach (Map item in items)
            {
                string action = Equals(item["action"], "set_text") ? "填写" : Equals(item["role"], "link") ? "链接" : "按钮";
                list.Items.Add("  " + action + "      " + item["name"] + (Equals(item["value"], "") ? "" : "    ·    " + item["value"]));
            }
            label = Ui.TextLabel(this, "", 13, false, Ui.Muted);
            label.Place(24, H - 208, W - 48, 33);
            input = Ui.Input(this, true);
            input.MaxLength = LiveCommon.MaxValue;
            input.AccessibleName = "填入纯文本";
            input.Place(24, H - 172, W - 48, 95);
            Feedback.Text = "操作可能产生实际效果，请仔细核对。";
            Feedback.ForeColor = Ui.Amber;
            Apply.Enabled = false;
            input.Enabled = false;
            label.Text = items.Length == 0 ? "此窗口暂时没有可用的标准控件。" : "选择一个控件。";
            list.SelectedIndexChanged += delegate
            {
                if (list.SelectedIndex < 0) { Apply.Enabled = false; return; }
                var item = items[list.SelectedIndex];
                input.Enabled = Equals(item["action"], "set_text");
                label.Set(input.Enabled ? "新内容会替换原文字，请勿填写密码。" : "将调用所选控件一次，请确认是否允许提交。");
                Apply.Set(input.Enabled ? "替换文字" : "执行一次");
                input.Text = "";
                Apply.Enabled = true;
            };
            // Return in a list box must not submit an action.
            AcceptButton = null;
        }
        protected override void Commit()
        {
            if (list.SelectedIndex < 0) return;
            var item = items[list.SelectedIndex];
            Id = (string)item["control_id"];
            Action = (string)item["action"];
            Value = Action == "set_text" ? input.Text : "";
            DialogResult = DialogResult.OK;
        }
    }
}
