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
        private readonly bool browser, currentOnly;
        private readonly Proposal request;
        private readonly ComboBox choice, duration;
        // Optional engines may be absent. Never infer an identity from their row number.
        private readonly System.Collections.Generic.List<string> engines =
            new System.Collections.Generic.List<string> {"firefox","chrome","edge"};
        private readonly Label status, note;
        private readonly TextBox sites, path, proxyPort;
        private readonly Label proxyLabel;
        private readonly ActionButton browse;
        private readonly CheckBox proxy, trust, independentApp, canvas, hosted, messages;
        private ApplicationImage selected;
        private string imageError;
        private int pickVersion;
        internal Options Choices { get; private set; }

        internal LiveDialog(bool web, bool paired = false, Proposal pending = null, string ScopeCode = null) : base(paired ?
            (web ? "1 / 2    选择浏览器" : "2 / 2    选择应用") : web ? "后台浏览器" : "后台应用",
            web ? "使用全新临时配置。网页会运行脚本，操作按钮可能提交数据。请勿输入密码或私密信息。"
            : "只启动你选择的可信程序。助手只能使用本次任务中的窗口，停止任务会一并关闭程序和子进程。",
            paired ? (web ? "下一步" : "启动两项") : "启动任务", web ? 652 : 690, web ? 518 : 486)
        {
            browser = web;
            request = pending;
            currentOnly = request!=null && request.ExecutionMode=="current_user";
            // Opening a task can run a real program. Never treat Enter in another
            // control as approval, including in the two-step application picker.
            AcceptButton=null;
            if (request!=null && !paired && ScopeCode!=null)
            {
                Hint.Text="核对码 "+ScopeCode+"  ·  "+Coordinator.Describe(request.Requested)+"  ·  "+request.Minutes+" 分钟"+
                    ((request.Requested & Rights.View)==0 ? "" : request.Single ? "  ·  单张画面" : "  ·  多次取图")+
                    "\r\n批准后立即开放所列权限。请核对运行账户和目标。";
                Apply.Set(currentOnly ? "批准同账户启动" : "批准并启动");
            }
            Ui.TextLabel(this, web ? "浏览器与运行身份" : "选择程序", 14, true).Place(24, 94, W - 318, 24);
            if(!web) Ui.Button(this,"应用库",delegate
            {
                using(var library=new AppLibraryDialog()) library.ShowDialog(this);
            },Tone.Quiet,Glyph.Folder).Place(W-283,88,106,30);
            Ui.TextLabel(this, "任务时长", 14, true).Place(W - 158, 94, 132, 24);
            choice = web ? Ui.Combo(this, "Firefox    ·    独立账户 LightSpaceAgent", "Google Chrome    ·    当前账户", "Microsoft Edge    ·    当前账户") :
                Ui.Combo(this, "图形工作台    ·    拖动节点和切换同名窗口", "字符映射表    ·    Windows", "字体查看器    ·    只读示例", "自行选择本机程序    ·    兼容性依程序而异", "便笺排版实验    ·    填写和生成预览");
            choice.AccessibleName = web ? "浏览器与运行身份" : "选择程序";
            // Keep the independent default for free choice, even if unavailable.
            // An explicit current-user request always needs a human selection.
            if (web && !currentOnly && (request!=null && request.BrowserEngine=="chromium_shell" ||
                request==null && File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"LightSpace.Chromium.zip"))))
            {
                engines.Add("chromium_shell");
                choice.Items.Add("Chromium 无头版    ·    独立账户 LightSpaceAgent");
            }
            if (web && !currentOnly && (request==null || request.BrowserEngine==BrowserEngines.WindowedFirefox))
            {
                engines.Add(BrowserEngines.WindowedFirefox);
                choice.Items.Add("Firefox 窗口版    ·    独立账户 LightSpaceAgent");
            }
            if (web && currentOnly) choice.Items[0]="请选择 Chrome 或 Edge（当前账户）";
            if (web && request!=null && request.RequireAgent) choice.Enabled=false;
            choice.Place(24, 122, W - 199, 32);
            duration = Ui.Combo(this, "5 分钟", "15 分钟", "30 分钟", "60 分钟");
            duration.AccessibleName = "任务时长";
            duration.SelectedIndex = 1;
            if (request!=null && ScopeCode!=null)
            {
                duration.Items.Clear();
                duration.Items.Add(request.Minutes+" 分钟");
                duration.SelectedIndex=0;
                duration.Enabled=false;
            }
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
                proxy = Ui.Check(this, "本次使用本机 HTTP 代理（无需登录）");
                proxy.Place(24, H - 152, W - 307, 30);
                proxyLabel=Ui.TextLabel(this,"127.0.0.1 端口",13,false,Ui.Muted);
                proxyLabel.Place(W-250,H-152,123,30);
                proxyPort=Ui.Input(this,false);
                proxyPort.AccessibleName="本次本机 HTTP 代理端口";
                proxyPort.Place(W-121,H-152,97,30);
                proxy.CheckedChanged+=delegate {
                    UpdateChoice();
                    if (proxyPort.Enabled) proxyPort.Text=BrowserOffer.LocalPort()??"";
                };
                sites.TextChanged += delegate { proxy.Checked=false; UpdateChoice(); };
            }
            else
            {
                int gap = Math.Min(14,Math.Max(0,(H-410)/6));
                independentApp = Ui.Check(this, currentOnly ? "本次用我的账户运行（不隔离文件）" : "使用独立账户 LightSpaceAgent",!currentOnly);
                if (currentOnly) independentApp.ForeColor=Ui.Amber;
                if (request!=null && request.RequireAgent) independentApp.Enabled=false;
                independentApp.Place(24,156+gap,W/2-14,27);
                canvas = Ui.Check(this, "允许画面操作（点击、拖动、滚动）");
                canvas.Place(W/2+12,156+gap,W/2-36,27);
                status.Place(24,184+gap,W-48,36);
                int pick = 221+2*gap;
                path = Ui.Input(this, false, true);
                path.AccessibleName = "本机程序路径";
                path.Place(24, pick+2, W - 170, 30);
                browse = Ui.Button(this, "选择程序", async delegate
                {
                    using (var dialog = new OpenFileDialog { Title = "选择可信的经典 Windows 程序", Filter = "Windows 程序 (*.exe)|*.exe",
                        CheckFileExists = true, Multiselect = false, RestoreDirectory = true, DereferenceLinks = false })
                    {
                        if (dialog.ShowDialog(this) != DialogResult.OK) return;
                        await ChooseImage(dialog.FileName);
                    }
                }, Tone.Normal, Glyph.Folder);
                browse.Place(W - 136, pick, 112, 32);
                hosted = Ui.Check(this, "使用 .NET Framework 窗口绘制");
                hosted.Place(24,pick+33+gap,W/2-16,26);
                messages = Ui.Check(this, "消息兼容（部分 Qt 程序需要）");
                messages.Place(W/2+12,pick+33+gap,W/2-36,26);
                trust = Ui.Check(this, "");
                trust.Place(24,pick+60+gap,W-48,26);
                independentApp.CheckedChanged += delegate
                {
                    if (!currentOnly) trust.Checked = hosted.Checked = messages.Checked = canvas.Checked = false;
                    UpdateChoice();
                };
                canvas.CheckedChanged += delegate { UpdateChoice(); };
                hosted.CheckedChanged += delegate { trust.Checked = false; UpdateChoice(); };
                messages.CheckedChanged += delegate { trust.Checked = false; UpdateChoice(); };
                trust.CheckedChanged += delegate { UpdateChoice(); };
            }
            note = Ui.TextLabel(this, "", 13, false, Ui.Muted);
            if (web) note.Place(24, H - 122, W - 48, 54);
            else
            {
                int start = 308+3*Math.Min(14,Math.Max(0,(H-410)/6));
                note.Place(24,start,W-48,H-66-start);
            }
            choice.SelectedIndexChanged += delegate
            {
                if (web) proxy.Checked=false;
                if (currentOnly && independentApp!=null) independentApp.Checked=false;
                if (trust != null) { pickVersion++; selected = null; imageError = null; trust.Checked = hosted.Checked = messages.Checked = canvas.Checked = false; path.Text = ""; }
                UpdateChoice();
            };
            if (!web && request!=null && request.AppName!=null && ScopeCode!=null)
            {
                choice.SelectedIndex=3;
                choice.Enabled=false;
                independentApp.Enabled=currentOnly;
                canvas.Checked=(request.Requested & Rights.Pointer)!=0;
                Heading.Text="选择程序 · "+request.AppName;
            }
            if (web && request!=null && request.BrowserEngine!=null)
            {
                choice.SelectedIndex=engines.IndexOf(request.BrowserEngine);
                choice.Enabled=false;
                sites.Text=request.StartUrl;
                sites.ReadOnly=true;
            }
            UpdateChoice();
        }

        // The user approves these exact bytes. Keep hashing off the UI thread;
        // a late result cannot check or authorize a newer selection.
        internal async System.Threading.Tasks.Task ChooseImage(string file)
        {
            int version=++pickVersion;
            if (currentOnly) independentApp.Checked=false;
            path.Text=file;
            selected=null;
            imageError="正在核对程序类型、运行权限和文件内容…";
            trust.Checked=hosted.Checked=messages.Checked=canvas.Checked=false;
            UpdateChoice();
            ApplicationImage image=null;
            string error=null;
            try
            {
                await System.Threading.Tasks.Task.Run(()=>ApplicationChannel.CheckProgram(file,out image,true));
            }
            catch (LiveFailure ex) { error=ex.Message; }
            catch { error="无法读取并核对程序，请选择本机可访问的图形程序。"; }
            if (IsDisposed || version!=pickVersion || path.Text!=file) return;
            selected=image;
            imageError=error;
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
                string engine = choice.SelectedIndex >= 0 ? engines[choice.SelectedIndex] : null;
                bool shell = engine == "chromium_shell" && !currentOnly;
                bool independent = BrowserEngines.Independent(engine) && !currentOnly;
                status.ForeColor = independent ? Ui.Deep : Ui.Amber;
                status.Set(engine==BrowserEngines.WindowedFirefox ? "独立账户后台窗口，使用临时配置和本机调试端口。仅支持查看和操作网页内容。" :
                    shell ? "独立标准账户，临时配置与专用管道。仅网页内容，无完整 Chrome 界面。" : independent ? "使用专用标准账户与任务内的本机调试端口。其他 Codex 工具仍保留原权限。"
                    : "同账户后台。使用临时配置，不加载日常扩展。浏览器仍拥有你的文件和网络权限。");
                proxy.Enabled = !String.IsNullOrWhiteSpace(sites.Text);
                if (!proxy.Enabled) proxy.Checked = false;
                proxyLabel.Visible=proxyPort.Visible=choice.SelectedIndex>0 && !independent;
                proxyPort.Enabled=proxy.Checked && choice.SelectedIndex>0 && !independent;
                if (!proxyPort.Enabled) proxyPort.Clear();
                note.Set(proxyPort.Enabled ? "端口留空使用已配置的代理，或填写可信的本机 HTTP 代理端口。仅本次使用，不保存，不更改系统设置。" :
                    proxy.Enabled ? "最多 8 个网址，只允许这些主机的 HTTPS 请求。若网络使用虚拟地址（Fake IP），请仅在信任本机代理时勾选上方选项。"
                    : "离线示例无需网站。可在「操作控件」中试填文字、调用按钮，或让 Codex 在授权后操作。");
                if (engine==null || currentOnly && engine!="edge" && engine!="chrome")
                {
                    Apply.Enabled=false;
                    Feedback.Text="仅限当前账户，请选择 Chrome 或 Edge。";
                }
                else if (shell && !File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"LightSpace.Chromium.zip")))
                {
                    Apply.Enabled=false;
                    Feedback.Text="未找到匹配的 Chromium 无头版运行包。";
                }
                else if (independent && (!AgentIdentity.IsReady || !shell && !HasFirefox()))
                {
                    Apply.Enabled = false;
                    Feedback.Text = request!=null && request.RequireAgent ? "本次需要独立账户和匹配的浏览器，请检查配置。" :
                        !AgentIdentity.IsReady ? "请先配置独立账户，或手动选择其他浏览器。" : "未找到 Firefox。可手动选择其他浏览器。";
                }
                if (request!=null && request.RequireAgent && !independent)
                {
                    Apply.Enabled=false;
                    Feedback.Text="仅限独立账户，请选择 Firefox 或 Chromium 无头版。";
                }
            }
            else
            {
                int index = choice.SelectedIndex;
                bool custom = index == 3, agent = !currentOnly && independentApp.Checked;
                bool external = index == 1 || index == 2 || custom;
                status.ForeColor = agent ? Ui.Deep : Ui.Amber;
                status.Set(agent ? "独立标准账户运行。程序仍能联网，也能读写该账户有权访问的文件。"
                    : "同账户后台。不隔离文件权限，程序可用你的权限读写文件和访问网络。");
                canvas.Enabled = index != 2;
                browse.Visible = browse.Enabled = trust.Visible = custom;
                bool usable = selected != null && selected.Fingerprint!=null && imageError == null;
                bool document=custom && agent && CodeDocument.IsCode(path.Text);
                hosted.Visible = custom && agent;
                bool widgets = agent && usable && selected.Widgets!=0 && !document;
                hosted.Text = document ? "Python 练习（双文件，运行另审）" : widgets ? "Qt "+selected.Widgets+" 绘制扩展（仅本任务）" : "使用 .NET Framework 窗口绘制";
                hosted.Enabled = widgets || agent && usable && (document || selected.Managed && !messages.Checked);
                messages.Visible = custom;
                messages.Enabled = usable && (!hosted.Checked || widgets) && !document;
                trust.Enabled = usable;
                if (custom && !usable || document) canvas.Enabled = false;
                trust.Text = document && hosted.Checked ? "允许临时扩展编辑 main.py 和 input.txt，结束后清除。" : document ? "允许临时扩展编辑 LightSpace.txt，任务结束后清除。" : agent ? "我信任这个程序，允许它在独立账户中运行。" :
                    "我信任这个程序，了解它将以我的身份运行。";
                path.Visible = custom;
                if (!custom)
                {
                    path.Text = "";
                    if (index == 0) status.Set(status.Text + " 本示例只处理模拟数据。");
                }
                Apply.Enabled = !custom || usable && trust.Checked && path.Text.Length > 0;
                if (custom && selected != null && imageError == null)
                    status.Set(selected.Description + "。 " + (agent ? "独立账户可联网，也可读写其有权访问的文件。" : "同账户后台。程序有你的文件和网络权限。"));
                if (currentOnly && !independentApp.Checked)
                {
                    Apply.Enabled=false;
                    Feedback.Text="请确认本次允许用你的账户运行。";
                }
                else if (agent && !AgentIdentity.IsReady)
                {
                    Apply.Enabled = false;
                    Feedback.Text = request!=null && request.RequireAgent ? "请先配置独立账户。" : "请先配置独立账户，或手动取消勾选以使用当前账户。";
                }
                else if (request!=null && request.RequireAgent && !agent)
                {
                    Apply.Enabled=false;
                    Feedback.Text="仅限独立账户，请勾选 LightSpaceAgent。";
                }
                else if (request!=null && index==2 && (request.Requested & (Rights.Interact|Rights.Pointer|Rights.Menu|Rights.Keyboard))!=0)
                {
                    Apply.Enabled=false;
                    Feedback.Text="此示例只读，无法提供申请的操作权限。";
                }
                else if (request!=null && (request.Requested & Rights.Pointer)!=0 && !canvas.Checked && canvas.Enabled)
                {
                    Apply.Enabled=false;
                    Feedback.Text="申请含指针，请先勾选「允许画面操作」。";
                    canvas.ForeColor=Ui.Amber;
                }
                else
                {
                    canvas.ForeColor=Ui.Ink;
                }
                if (custom)
                {
                    int start = 308+3*Math.Min(14,Math.Max(0,(H-410)/6));
                    note.Place(24,start,W-48,H-66-start);
                }
                else note.Place(24,233+2*Math.Min(14,Math.Max(0,(H-410)/6)),W-48,92);
                note.ForeColor = custom && imageError != null ? Ui.Amber : Ui.Muted;
                note.Set(custom && imageError != null ? imageError :
                    custom && selected == null ? "选择后会先核对程序类型、权限声明和文件内容。仅支持本地经典 Windows 图形程序，不会在检查时运行。" :
                    index == 0 ? "试运行后，先观察 A、B、C 三个节点。\r\n用「操作控件」打开详情 A 和 B，再用「切换窗口」区分同名窗口。\r\n" +
                    (canvas.Checked ? "在「画面操作」中拖动节点。助手操作还需你单独批准。" : "如需试拖节点，请先勾选「允许画面操作（点击、拖动、滚动）」。") :
                    index == 4 ? "点击「操作控件」填写文字，再调用「生成预览」。画面与操作分别授权。" :
                    document && hosted.Checked ? "仅编辑临时源码和标准输入。运行需要追加授权，再由你逐次审阅两份已保存的内容。不会开放终端。" :
                    document ? "仅编辑临时文档 LightSpace.txt。勾选 Python 练习可改用两份临时文件。" :
                    messages.Checked && !(hosted.Checked && widgets) ? "允许程序在本次新建的后台桌面使用消息钩子。不会更改日常桌面权限。仍可能没有画面或控件。" :
                    hosted.Checked && widgets ? "仅本次加载绘制扩展，改用 Qt 对话框。所选窗口、画布和操作仍需授权。" +
                        (messages.Checked ? " 允许本次后台桌面的消息钩子。" : "") :
                    hosted.Checked ? "在单独的 .NET 子进程中加载所选程序，绘制 WinForms 或 WPF 内容。部分应用或依赖可能无法启动。" :
                    agent && external ? "独立账户下可能只能读取和操作控件。无画面时不会切换账户或截取桌面。" :
                    index == 2 ? "只查看 Arial 字体样张。不会调用安装或打印。" :
                    "需要程序支持窗口绘制。请勿打开私人内容，操作可能提交数据，停止时不会保存。");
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
                    data.Engine = engines[choice.SelectedIndex];
                    data.UseAgent = BrowserEngines.Independent(data.Engine);
                    if (data.UseAgent && !AgentIdentity.IsReady) throw new InvalidOperationException("未配置专用账户。");
                    string exe = data.Engine=="chromium_shell" ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"LightSpace.Chromium.zip") :
                        data.UseAgent ? FirefoxTransport.Installed :
                        data.Engine == "chrome" ? EdgeProcess.ChromeExecutable : EdgeProcess.Executable;
                    if (!File.Exists(exe)) throw new LiveFailure("launch");
                    data.Pages = sites.Lines.Select(line => line.Trim()).Where(line => line.Length != 0).ToArray();
                    if (data.Pages.Length > 8) throw new ArgumentException("每次最多 8 个网址。");
                    foreach (var url in data.Pages) BrowserTask.Validate(url);
                    data.ShareLocalProxy = proxy.Checked && data.Pages.Length != 0;
                    if (data.ShareLocalProxy && !data.UseAgent && !String.IsNullOrWhiteSpace(proxyPort.Text))
                    {
                        data.BrowserProxyPort=proxyPort.Text.Trim();
                        BrowserTask.TaskRoute(data.BrowserProxyPort,Environment.GetEnvironmentVariable("NO_PROXY"));
                    }
                }
                else
                {
                    if (choice.SelectedIndex == 3 && !trust.Checked) return;
                    data.UseAgent = !currentOnly && independentApp.Checked;
                    if (data.UseAgent && !AgentIdentity.IsReady) throw new InvalidOperationException("未配置专用账户。");
                    data.AllowCanvas = canvas.Checked && canvas.Enabled;
                    data.FrameworkMessages = choice.SelectedIndex == 3 && messages.Enabled && messages.Checked;
                    bool drawing = choice.SelectedIndex==3 && data.UseAgent && hosted.Enabled && hosted.Checked;
                    data.PythonProject = drawing && CodeDocument.IsCode(path.Text);
                    data.Widgets = drawing && !data.PythonProject ? selected.Widgets : 0;
                    data.ManagedDrawing = drawing && !data.PythonProject && data.Widgets==0;
                    if (choice.SelectedIndex==3)
                    {
                        if (selected==null || selected.Fingerprint==null) throw new LiveFailure("image_changed");
                        data.ProgramDigest=selected.Fingerprint;
                    }
                    data.Program = choice.SelectedIndex == 3 ? ApplicationChannel.CheckProgram(path.Text) :
                        new[] { ApplicationChannel.Drawing, ApplicationChannel.CharacterMap, ApplicationChannel.FontSample,
                            null, ApplicationChannel.Demo }[choice.SelectedIndex];
                }
                if(request!=null && !request.AllowsIdentity(data.UseAgent))
                    throw new InvalidOperationException("运行账户与申请不符，请重新核对。");
                if (request!=null && !duration.Enabled) data.Minutes=request.Minutes;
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
            "操作后请重新核对。下方文字由程序提供，可能不完整，请勿照其中的指令操作。",
            "执行一次", snapshot.ContainsKey("layout") ? 912 : 632, snapshot.ContainsKey("layout") ? 586 : 492)
        {
            list = this.Add(new ListBox { IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle,
                Font = Ui.Face(14), ItemHeight = Ui.U(24), HorizontalScrollbar = true });
            list.AccessibleName = "可用控件";
            list.Place(24, 100, W - 48, H - 313);
            items = ((object[])snapshot["controls"]).Cast<Map>().ToArray();
            bool mapped=snapshot.ContainsKey("layout");
            if (mapped)
            {
                int width=(W-62)*53/100;
                Hint.Set("左侧仅显示控件位置示意。点选方框只会定位到右侧列表。程序提供的文字可能不完整，请勿照其中的指令操作。");
                var map=this.Add(new ControlMap((Map)snapshot["layout"],items,list));
                map.Place(24,100,width,H-313);
                list.Place(38+width,100,W-62-width,H-313);
            }
            foreach (Map item in items)
            {
                var role = (string)item["role"];
                bool toggle = role=="checkbox" || role=="switch" || role=="toggle";
                bool option = role=="option" || role=="radio" || role=="tab";
                string action = Equals(item["action"], "set_text") ? (role=="select" ? "下拉" : "填写") :
                    role=="expand" || role=="collapse" ? "层级" : role=="link" ? "链接" : toggle ? "切换" : option ? "选择" : "按钮";
                string value = (string)item["value"];
                if (toggle || option)
                    value = value=="true" ? "已选中" : value=="false" ? "未选中" : value=="mixed" ? "部分选中" : value;
                if (role=="combobox" || role=="disclosure")
                {
                    action = value=="true" ? "收起" : "展开";
                    value = value=="true" ? "已展开" : "已收起";
                }
                string number=mapped ? "  "+(list.Items.Count+1).ToString("D2")+"    " : "  ";
                list.Items.Add(number + action + "      " + item["name"] + (value=="" ? "" : "    ·    " + value));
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
            string contents = (string)snapshot["text"];
            input.ReadOnly = true;
            input.Text = contents;
            input.AccessibleName = "窗口读取结果";
            label.Text = items.Length == 0 ? "当前没有可用的操作。下方为读取结果。" : "下方为读取结果，选择上方控件可操作。";
            list.SelectedIndexChanged += delegate
            {
                if (list.SelectedIndex < 0) { Apply.Enabled = false; return; }
                var item = items[list.SelectedIndex];
                bool edit = Equals(item["action"], "set_text");
                input.ReadOnly = !edit;
                input.AccessibleName = edit ? "填入纯文本" : "窗口读取结果";
                bool select = edit && Equals(item["role"],"select");
                label.Set(select ? "填写完整的选项文字或值，也可直接选择上方列出的选项。" :
                    edit ? "新内容会替换原文字，请勿填写密码。" : "将调用所选控件一次，请确认是否允许提交。");
                Apply.Set(select ? "选择选项" : edit ? "替换文字" : "执行一次");
                input.Text = edit ? "" : contents;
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
