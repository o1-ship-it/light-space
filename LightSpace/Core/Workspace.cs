using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal enum SpaceKind { Note, Files, Window, Reader, Browser, Application, Lab }

    [Flags]
    internal enum Rights { None = 0, View = 1, Read = 2, Write = 4, Navigate = 8, Stop = 16, Interact = 32, Execute = 64, Pointer = 128, Keyboard = 256, Menu = 512, Press = 1024 }

    internal sealed class Options
    {
        internal SpaceKind Kind;
        internal bool UseAgent;
        internal string Engine;
        internal string Program, ProgramDigest;
        internal bool AllowCanvas, ManagedDrawing, FrameworkMessages;
        internal int Widgets;
        internal bool PythonProject;
        internal string MaterialFormat;
        internal byte[] MaterialBytes;
        // Set only by the trusted agent entry point, never decoded from MCP.
        internal string FileDesktop;
        internal bool TextOnly;
        internal KeyValuePair<string, byte[]>[] Snapshots;
        internal int Minutes = 15;
        internal string Folder;
        internal bool SampleFiles, AllowOutputs;
        internal WindowTarget Target;
        internal bool AllowWindowControls;
        internal string[] Pages = new string[0];
        internal bool UseLocalProxy;
        internal bool ShareLocalProxy;
        // Set only by the local approval dialog, never by the MCP caller.
        internal bool LocalVerification, PublicHttps;
        internal string BrowserProxyPort;
        internal System.Net.IPEndPoint ApprovedRoute;
        internal string NoteTitle = "本周计划";
        internal string NoteBody = "周一   整理资料，列出待确认的问题\r\n周三   与同伴核对进展，补齐关键数据\r\n周五   完成初稿，留出时间复核";
    }

    internal sealed class Frame
    {
        internal readonly byte[] Png;
        internal readonly int Width, Height;
        internal readonly string Source, Quality, Ticket;
        internal readonly DateTime At = DateTime.UtcNow;

        internal Frame(Bitmap bitmap, string source, string quality, string ticket = null)
        {
            Width = bitmap.Width;
            Height = bitmap.Height;
            Source = source;
            Quality = quality;
            Ticket = ticket;
            using (var stream = new MemoryStream())
            {
                bitmap.Save(stream, ImageFormat.Png);
                Png = stream.ToArray();
            }
        }

        internal object ForClient()
        {
            if (Png.Length > 8 * 1024 * 1024) throw new InvalidOperationException("该帧超过 8 MiB 传输上限。");
            if (Ticket != null) return Wire.Image(Png,new { source = Source, quality = Quality, width = Width,
                height = Height, capturedUtc = At.ToString("o"), frame_id = Ticket, validForSeconds = 60 });
            return Wire.Image(Png, new { source = Source, quality = Quality, width = Width, height = Height, capturedUtc = At.ToString("o") });
        }
    }

    // Created by a human action. No launch command, raw path, or free-form URL is accepted by the bridge.
    internal sealed class Workspace : IDisposable
    {
        internal readonly string Id = Guid.NewGuid().ToString("N");
        internal readonly SpaceKind Kind;
        internal Rights Available { get; private set; }
        internal Rights Requestable
        {
            get { return Kind == SpaceKind.Window && window != null ?
                Available | Rights.Read | Rights.Interact : Available; }
        }

        // Only called after a new local decision for this exact, still-live lease.
        internal void ApproveSharedControls()
        {
            if (Kind != SpaceKind.Window || shared != null || !Valid || windowTarget == null)
                throw new InvalidOperationException("共享目标已失效，请重新选择。");
            try
            {
                windowTarget.Validate();
                var controls = new SharedWindowControls(windowTarget, window);
                if (!window.IsValid) throw new InvalidOperationException();
                shared = controls;
                Available |= Rights.Read | Rights.Interact;
            }
            catch (Exception)
            {
                throw new InvalidOperationException("原窗口已变化或不支持读取控件。未扩大授权。");
            }
        }
        internal readonly string Description;
        internal readonly string Scope;
        internal readonly LabTask Lab;
        internal readonly bool PythonProject;
        private readonly ProgramReview projectReview;
        // Only the local owner may inspect or export this copy after a
        // disconnect. Never use it to answer an assistant result request.
        internal sealed class ReviewedRun
        {
            internal readonly LabProgram Program;
            internal readonly LabResult Result;
            internal ReviewedRun(LabProgram program,LabResult result) { Program=program; Result=result; }

            internal string Text()
            {
                var body=new System.Text.StringBuilder();
                body.AppendLine("轻境 · 已审核的 Python 运行记录").AppendLine(Program.Id).AppendLine(Result.Summary);
                Action<string,string> section=(label,text)=>{
                    body.AppendLine().Append("— ").Append(label).Append(" · ").Append(text.Length)
                        .Append(" UTF-16 · ").AppendLine(Program.Id).Append(text).AppendLine();
                };
                section("main.py",Program.Code);
                section("input.txt",Program.Stdin);
                section("stdout",Result.Output);
                section("stderr",Result.Errors);
                if (Result.Diagnostics.Length>0) section("diagnostics",Result.Diagnostics);
                return body.ToString();
            }
        }
        internal volatile ReviewedRun LastProject;
        internal bool CodeEditor { get { return PythonProject || Engine == "vscode_document"; } }
        internal ProgramReview Programs { get { return Lab == null ? projectReview : Lab.Programs; } }
        private readonly AgentTask agent;
        private readonly DesktopTask note;
        private readonly FileTask files;
        private readonly BrowserTask reader;
        private readonly WindowLease window;
        private readonly WindowTarget windowTarget;
        private SharedWindowControls shared;
        private readonly ILiveSurface live;
        internal void EndPublicNetwork()
        {
            if (!PublicHttps) return;
            if (agentBrowser) ((RemoteSurface)live).InterruptBrowser();
            else LocalBrowser.CloseNetwork();
        }
        internal readonly bool PublicHttps;
        internal string NetworkScope
        {
            get { return Kind!=SpaceKind.Browser ? null : PublicHttps ? "public_https" :
                LocalBrowser!=null && LocalBrowser.LocalVerification ? "site_and_verification" :
                sites!=null && sites.Length==1 && sites[0]=="离线实验页" ? "offline" : "sites"; }
        }
        internal WebSurface LocalBrowser { get { return live as WebSurface; } }
        private readonly string[] sites;
        private volatile int liveIndex, livePosition;
        private readonly bool agentBrowser;
        internal readonly string Engine;
        private readonly IDisposable backend;
        private int closed, revision;
        private volatile string title, body;
        private volatile Frame lastFrame;
        private volatile string[] inputs = new string[0], outputs = new string[0];

        internal string Title { get { return title; } }
        internal string Body { get { return body; } }
        internal Frame LastFrame { get { return lastFrame; } }
        internal string[] Inputs { get { return inputs; } }
        internal string[] Outputs { get { return outputs; } }
        internal readonly bool AgentApp, DrawForms, QtWidgets;
        internal bool IsAgent { get { return agent != null || agentBrowser || AgentApp || Lab != null; } }
        internal bool IsLive { get { return live != null; } }
        internal string ExecutionMode
        {
            get
            {
                if (Kind == SpaceKind.Window) return "shared_window";
                if (Kind == SpaceKind.Application || Kind == SpaceKind.Browser)
                    return IsAgent ? "independent" : "current_user";
                return null;
            }
        }
        internal string ExecutionIdentity { get { return IsAgent ? "light_space_agent" : "current_user"; } }
        internal int PageCount { get { return sites != null ? sites.Length : agent != null ? agent.Count : note != null ? note.PageCount : reader != null ? reader.Count : 1; } }
        internal int Page { get { return IsLive ? liveIndex + 1 : agent != null ? agent.Page : note != null ? note.Page : reader != null ? reader.Current + 1 : 1; } }
        internal string Mode { get { return Kind.ToString().ToLowerInvariant(); } }
        internal int Revision { get { return Volatile.Read(ref revision); } }
        internal int Position { get { return IsLive ? livePosition : agent != null ? agent.Position : reader == null ? 0 : reader.Position; } }
        internal bool Scrollable { get { return Kind == SpaceKind.Browser || (agent != null ? agent.Scrollable : reader != null && reader.Scrollable); } }
        internal bool Truncated { get { return agent != null ? agent.Truncated : reader != null && reader.Truncated; } }
        internal bool Valid { get { return Volatile.Read(ref closed) == 0 && (Lab == null || Lab.Valid) && (live == null || live.Valid) && (agent == null || agent.IsValid) && (window == null || window.IsValid) &&
            (note == null || note.IsValid) && (files == null || files.IsValid) && (reader == null || reader.IsValid); } }

        private string Site(int index) { return sites != null ? sites[index] : agent != null ? agent.Sites[index] : reader.Host(index); }

        internal static string Label(SpaceKind kind)
        {
            switch (kind)
            {
                case SpaceKind.Files: return "文件整理";
                case SpaceKind.Window: return "窗口观察";
                case SpaceKind.Reader: return "资料阅读";
                case SpaceKind.Browser: return "后台浏览器";
                case SpaceKind.Application: return "后台应用";
                case SpaceKind.Lab: return "实验室";
                default: return "后台便笺";
            }
        }

        internal Workspace(Options options, CancellationToken startup = default(CancellationToken))
        {
            Kind = options.Kind;
            PublicHttps=options.PublicHttps;
            if (PublicHttps && (Kind!=SpaceKind.Browser || options.Pages==null || options.Pages.Length!=1 ||
                (options.UseAgent ? !BrowserEngines.Independent(options.Engine) : options.Engine!="edge" && options.Engine!="chrome")))
                throw new LiveFailure("scope");
            // AgentTask rejects all personal-window targets before creating a worker.
            if (options.AllowWindowControls && Kind != SpaceKind.Window)
                throw new LiveFailure("scope");
            if (options.BrowserProxyPort!=null && (Kind!=SpaceKind.Browser || options.UseAgent && !BrowserEngines.Independent(options.Engine) ||
                !options.ShareLocalProxy || options.Pages==null || options.Pages.Length==0))
                throw new LiveFailure("scope");
            if ((options.AllowCanvas || options.ManagedDrawing || options.Widgets!=0 || options.FrameworkMessages || options.PythonProject || options.ProgramDigest!=null) && Kind != SpaceKind.Application) throw new LiveFailure("scope");
            Available = Rights.Stop;
            try
            {
                if (Kind == SpaceKind.Lab)
                {
                    Engine = options.Engine;
                    Lab = new LabTask(options, startup);
                    backend = Lab;
                    Available |= Rights.Read | Rights.Write;
                    if (Engine != "documents") Available |= Rights.Execute;
                    Description = "独立账户 · " + LabSpec.Label(Engine);
                    Scope = Lab.Material.Length == 0 ? "未选材料" : Lab.Format.ToUpperInvariant() + " 正文快照" +
                        (Lab.Truncated ? "（已截断）" : "");
                    return;
                }
                if (options.MaterialBytes != null || options.MaterialFormat != null)
                    throw new InvalidOperationException("其他任务不接收实验材料。");
                if (Kind == SpaceKind.Browser || Kind == SpaceKind.Application)
                {
                    if (options.Target != null || options.Folder != null || options.Snapshots != null || options.ApprovedRoute != null ||
                        options.FileDesktop != null || options.UseLocalProxy || options.Pages == null)
                        throw new LiveFailure("scope");
                    Available |= Rights.View | Rights.Read;
                    if (Kind == SpaceKind.Browser)
                    {
                        Engine = options.Engine;
                        agentBrowser = BrowserEngines.Independent(Engine);
                        if (agentBrowser != options.UseAgent || !agentBrowser && Engine != "chrome" && Engine != "edge" ||
                            options.Program != null || options.Pages.Length > 8) throw new LiveFailure("scope");
                        var addresses = (string[])options.Pages.Clone();
                        if (options.LocalVerification && (agentBrowser || !VerificationScope.Supports(addresses)))
                            throw new LiveFailure("scope");
                        sites = addresses.Length == 0 ? new[] { "离线实验页" } :
                            Array.ConvertAll(addresses, address => BrowserTask.Validate(address).IdnHost);
                        var endpoint = options.ShareLocalProxy ? BrowserTask.SelectRoute(options.LocalVerification ? VerificationScope.Endpoints(addresses) : addresses,
                            options.BrowserProxyPort==null ? BrowserTask.LocalRoute() :
                            BrowserTask.TaskRoute(options.BrowserProxyPort,Environment.GetEnvironmentVariable("NO_PROXY"))) : null;
                        Scope = (PublicHttps ? "跨站 HTTPS · " : "") + String.Join("、", sites.Distinct());
                        Available |= Rights.Interact | Rights.Navigate;
                        Description = (agentBrowser ? "独立账户 · " : "当前账户 · ") + BrowserEngines.Description(Engine) +
                            (addresses.Length == 0 ? " · 离线实验页" : endpoint == null ? " · 已选站点" : " · 本机代理");
                        live = agentBrowser ? (ILiveSurface)new RemoteSurface(addresses, endpoint, startup, PublicHttps, Engine)
                            : new WebSurface(Engine, null, addresses, endpoint, startup, options.LocalVerification, PublicHttps);
                    }
                    else
                    {
                        if (options.Pages.Length != 0 || options.ShareLocalProxy || options.Engine != null ||
                            options.MaterialBytes != null || options.MaterialFormat != null || options.SampleFiles || options.AllowOutputs ||
                            options.TextOnly || options.AllowCanvas && options.Program == ApplicationChannel.FontSample ||
                            String.IsNullOrEmpty(options.Program)) throw new LiveFailure("scope");
                        if (options.ManagedDrawing && (!options.UseAgent || !Path.IsPathRooted(options.Program))) throw new LiveFailure("scope");
                        if (options.FrameworkMessages && (options.ManagedDrawing || !Path.IsPathRooted(options.Program)))
                            throw new LiveFailure("scope");
                        AgentApp = options.UseAgent;
                        QtWidgets = options.Widgets!=0;
                        if (QtWidgets && (!AgentApp || options.ManagedDrawing || !Path.IsPathRooted(options.Program) ||
                            options.ProgramDigest==null || options.Widgets!=5 && options.Widgets!=6)) throw new LiveFailure("scope");
                        DrawForms = AgentApp && (options.ManagedDrawing || options.Program == ApplicationChannel.Demo || options.Program == ApplicationChannel.Drawing);
                        bool document=AgentApp && CodeDocument.IsCode(options.Program);
                        if (document && (QtWidgets || options.ManagedDrawing || options.AllowCanvas || options.FrameworkMessages))
                            throw new LiveFailure("unsupported");
                        PythonProject = options.PythonProject;
                        if (PythonProject)
                        {
                            if (!document || options.ProgramDigest == null || options.ProgramDigest.Length != 64 ||
                                !Path.IsPathRooted(options.Program)) throw new LiveFailure("scope");
                            string missing = LabSpec.Missing("python");
                            if (missing != null) throw new InvalidOperationException(missing);
                            projectReview = new ProgramReview();
                            Available |= Rights.Execute;
                        }
                        if (options.AllowCanvas) Available |= Rights.Pointer;
                        if (AgentApp && !document && !DrawForms && Path.IsPathRooted(options.Program))
                            Available |= Rights.Press;
                        Scope = ApplicationChannel.Label(options.Program);
                        Description = (AgentApp ? "独立账户" : "当前账户") + " · 后台桌面 · " + Scope +
                            (options.FrameworkMessages ? " · 消息兼容" : "") +
                            (QtWidgets ? " · Qt "+options.Widgets+" 绘制扩展" : "");
                        Engine = PythonProject ? "vscode_python" : document ? "vscode_document" : QtWidgets ? "qt_widgets" : "win32";
                        if (document)
                        {
                            Available |= Rights.Interact;
                            Description += PythonProject ? " · 临时扩展 · main.py 和 input.txt · 运行另审" :
                                " · 临时扩展 · LightSpace.txt（结束后清除）";
                        }
                        else if (options.Program != ApplicationChannel.FontSample) Available |= Rights.Interact | Rights.Keyboard | Rights.Menu;
                        using (var selection=options.ProgramDigest==null ? null :
                            File.OpenRead(ApplicationChannel.CheckProgram(options.Program)))
                        {
                            if (selection!=null && ApplicationJob.Digest(selection)!=options.ProgramDigest)
                                throw new LiveFailure("image_changed");
                            startup.ThrowIfCancellationRequested();
                            live = AgentApp ? new RemoteSurface(options.Program, options.AllowCanvas, startup, options.ManagedDrawing, options.FrameworkMessages, options.Widgets, PythonProject) :
                                new RemoteSurface(options.Program, startup, options.AllowCanvas, options.FrameworkMessages);
                        }
                    }
                    backend = live;
                    return;
                }
                if (options.UseAgent)
                {
                    agent = new AgentTask(options, startup);
                    backend = agent;
                }
                switch (Kind)
                {
                    case SpaceKind.Note:
                        if (IsAgent)
                        {
                            title = options.NoteTitle;
                            body = options.NoteBody;
                            revision = 1;
                        }
                        else
                        {
                            note = DesktopTask.Start();
                            backend = note;
                            SetNote(options.NoteTitle, options.NoteBody);
                        }
                        Available |= Rights.Read | Rights.Write | Rights.View;
                        Description = IsAgent ? "独立账户 · 后台便笺" : "独立桌面 · 仅运行便笺";
                        Scope = "本次便笺的画面与纯文本";
                        break;
                    case SpaceKind.Files:
                        if (IsAgent)
                        {
                            inputs = agent.Inputs;
                            Description = options.AllowOutputs ? "独立账户 · 受限快照 · 输出待另存" : "独立账户 · 受限只读快照";
                        }
                        else
                        {
                            files = FileTask.Create(options.SampleFiles ? null : options.Folder, options.AllowOutputs,
                                options.SampleFiles ? Samples() : options.Snapshots, options.FileDesktop);
                            backend = files;
                            inputs = files.ListInputs();
                            Description = files.SecuritySummary;
                        }
                        Available |= Rights.Read;
                        if (options.AllowOutputs) Available |= Rights.Write;
                        Scope = options.SampleFiles ? "自带的 2 份示例资料" : options.Folder ?? "空白任务";
                        break;
                    case SpaceKind.Reader:
                        if (!IsAgent)
                        {
                            reader = new BrowserTask(options.Pages, startup, options.UseLocalProxy, options.TextOnly, options.ApprovedRoute);
                            backend = reader;
                        }
                        Available |= Rights.View | Rights.Read | Rights.Navigate;
                        Description = (IsAgent || options.TextOnly ? "独立账户 · 静态正文" : "独立 Edge") +
                            (options.Pages.Length == 0 ? " · 离线阅读" :
                            options.UseLocalProxy || options.ShareLocalProxy || options.ApprovedRoute != null ? " · 本机代理读取" : " · 直接读取");
                        Scope = options.Pages.Length == 0 ? "2 份离线示例" : String.Join("、", Enumerable.Range(0, PageCount).Select(Site).Distinct());
                        break;
                    case SpaceKind.Window:
                        if (options.Target == null) throw new InvalidOperationException("请先选择窗口。");
                        windowTarget = options.Target;
                        window = WindowLease.Open(windowTarget);
                        backend = window;
                        Available |= Rights.View;
                        if (options.AllowWindowControls)
                        {
                            shared = new SharedWindowControls(options.Target, window);
                            Available |= Rights.Read | Rights.Interact;
                        }
                        Description = options.Target.Description;
                        Scope = options.Target.Title;
                        break;
                    default: throw new ArgumentException("未知任务类型。");
                }
            }
            catch { if (backend != null) backend.Dispose(); throw; }
        }

        internal static KeyValuePair<string, byte[]>[] Samples()
        {
            return new[] {
                new KeyValuePair<string, byte[]>("项目计划.md", FileWire.Utf8.GetBytes("# 春日展览\n\n准备 8 张摄影作品，周三前完成文字校对，周五布展。\n")),
                new KeyValuePair<string, byte[]>("会议记录.txt", FileWire.Utf8.GetBytes("会议结论\n林舟负责选片，许夏负责检查说明文字。布展从周五下午三点开始。\n"))
            };
        }

        internal void SetNote(string newTitle, string text)
        {
            if (String.IsNullOrWhiteSpace(newTitle)) throw new ArgumentException("请填写标题。");
            if (IsAgent) agent.SetNote(newTitle, text);
            else note.SetNote(newTitle, text);
            title = newTitle;
            body = text;
            lastFrame = null;
            Interlocked.Increment(ref revision);
        }

        internal string ReadFile(string name, bool output)
        {
            return IsAgent ? agent.ReadFile(name, output) : output ? files.ReadOutput(name) : files.ReadInput(name);
        }

        internal void WriteOutput(string name, string text)
        {
            if (IsAgent)
            {
                agent.WriteOutput(name, text);
                outputs = outputs.Concat(new[] { name }).ToArray();
            }
            else
            {
                files.WriteOutput(name, text);
                outputs = files.ListOutputs();
            }
        }

        internal void Export(string name, string path)
        {
            if (IsAgent) agent.Export(name, path);
            else files.ExportOutput(name, path);
        }

        internal void ShowPage(int page, CancellationToken cancel = default(CancellationToken),Func<bool> confirm=null)
        {
            if (Kind == SpaceKind.Browser)
            {
                if (page < 1 || page > PageCount) throw new LiveFailure("scope");
                cancel.ThrowIfCancellationRequested();
                lastFrame = null;
                live.Open(page - 1,delegate {return !cancel.IsCancellationRequested && (confirm==null || confirm());});
                liveIndex = page - 1;
                livePosition = 0;
                Interlocked.Increment(ref revision);
            }
            else if (IsAgent && Kind == SpaceKind.Note)
            {
                if (page < 1 || page > PageCount) throw new ArgumentException("便笺页码超出范围。");
                lastFrame = agent.Capture(page);
            }
            else if (note != null)
            {
                using (var image = note.Capture(page))
                    lastFrame = new Frame(image, "独立桌面", "像素已核对");
            }
            else
            {
                if (IsAgent) agent.Open(page, cancel);
                else reader.Open(page - 1, cancel);
                lastFrame = null;
                Interlocked.Increment(ref revision);
            }
        }

        internal bool Scroll(int percent,Func<bool> confirm=null)
        {
            bool changed;
            if (IsLive)
            {
                int old = livePosition;
                livePosition = live.Scroll(percent,confirm);
                changed = old != livePosition;
            }
            else changed = IsAgent ? agent.Scroll(percent) : reader.Scroll(percent);
            if (changed)
            {
                lastFrame = null;
                Interlocked.Increment(ref revision);
            }
            return changed;
        }

        internal Frame Capture() { return Capture(false); }

        internal Frame Capture(bool action,bool canvasOnly=false)
        {
            // A refresh requested by the owner belongs to the local pane.
            lastFrame=null;
            var frame=ReadFrame(action,canvasOnly,null);
            PublishFrame(frame);
            return frame;
        }

        internal void PublishFrame(Frame frame)
        {
            if (closed!=0) throw new ObjectDisposedException("Workspace");
            lastFrame=frame;
        }

        // The coordinator calls PublishFrame under the grant lock only after
        // revalidating the connection. Never expose a pending assistant frame.
        internal Frame ReadFrame(bool action,bool canvasOnly,Func<bool> confirm)
        {
            if (canvasOnly && !QtWidgets) throw new LiveFailure("unsupported");
            if (action && (Available & Rights.Pointer) == 0) throw new LiveFailure("scope");
            if (closed != 0) throw new ObjectDisposedException("Workspace");
            Action allow=delegate { if (confirm!=null && !confirm()) throw new LiveFailure("expired"); };
            if (!IsLive) allow();
            Frame frame;
            if (IsLive)
            {
                string ticket = null;
                var remote=live as RemoteSurface;
                using (Bitmap image = remote!=null ? remote.Picture(action,out ticket,canvasOnly,confirm) :
                    ((WebSurface)live).Capture(allow))
                    frame = new Frame(image, Kind==SpaceKind.Application ? "后台应用" : BrowserEngines.Description(Engine),
                        Kind == SpaceKind.Browser ? "网页视口" : CodeEditor ? "VS Code · 临时文档工作台" :
                        canvasOnly ? "Qt · 场景画布" : QtWidgets ? "Qt · 窗口客户区" : DrawForms ? ".NET · 窗口内容" :
                        AgentApp ? "窗口内容 · 有效像素" : "PrintWindow · 有效像素", ticket);
            }
            else if (IsAgent) frame = agent.Capture();
            else if (window != null)
            {
                using (Bitmap image = window.Capture(allow))
                    frame = new Frame(image, window.Source, window.Quality);
            }
            else if (note != null)
            {
                using (Bitmap image = note.Capture()) frame = new Frame(image, "独立桌面", "像素已核对");
            }
            else if (reader != null)
            {
                using (Bitmap image = reader.Capture()) frame = new Frame(image, "Edge", Truncated ? "阅读视图已截断" : "阅读视图");
            }
            else throw new InvalidOperationException("文件任务没有图形画面。");
            if (closed != 0) throw new ObjectDisposedException("Workspace");
            return frame;
        }

        // Internal agent operation. The broker receives a bounded RGB buffer,
        // never a transferable screenshot handle or user-supplied container.
        internal Bitmap AgentPicture(int page)
        {
            if (note != null) return note.CaptureSurface(page);
            if (reader != null && page == 0) return reader.Capture();
            throw new InvalidOperationException("当前任务不支持取图。");
        }

        internal string ReadChunk(int from, out int? next)
        {
            if (IsAgent) return agent.ReadChunk(from, out next);
            string text = reader.Text;
            if (from < 0 || from > text.Length || (from < text.Length && Char.IsLowSurrogate(text[from])))
                throw new ArgumentException("正文偏移量无效。");
            int to = Math.Min(from + 12000, text.Length);
            if (to < text.Length && Char.IsLowSurrogate(text[to])) to--;
            next = to == text.Length ? (int?)null : to;
            return text.Substring(from, to - from);
        }

        internal void Pointer(string ticket,string kind,int x,int y,int tx,int ty,Func<bool> confirm=null)
        {
            if (Kind != SpaceKind.Application || (Available & Rights.Pointer) == 0 || !Valid)
                throw new LiveFailure("scope");
            lastFrame = null;
            Interlocked.Increment(ref revision);
            ((RemoteSurface)live).Gesture(ticket,kind,x,y,tx,ty,confirm ?? LocalAction);
        }

        internal Map[] MenuCommands()
        {
            if (Kind!=SpaceKind.Application || (Available & Rights.Menu)==0 || !Valid) throw new LiveFailure("scope");
            return ((RemoteSurface)live).MenuCommands();
        }

        internal void InvokeMenu(string id,Func<bool> confirm=null)
        {
            if (Kind!=SpaceKind.Application || (Available & Rights.Menu)==0 || !Valid) throw new LiveFailure("scope");
            lastFrame=null;
            Interlocked.Increment(ref revision);
            ((RemoteSurface)live).InvokeMenu(id,confirm ?? LocalAction);
        }

        internal Map[] KeyTargets()
        {
            if (Kind!=SpaceKind.Application || (Available & Rights.Keyboard)==0 || !Valid) throw new LiveFailure("scope");
            return ((RemoteSurface)live).KeyTargets();
        }

        internal bool AppKey(string id,string key,string value,Func<bool> confirm=null)
        {
            if (Kind!=SpaceKind.Application || (Available & Rights.Keyboard)==0 || !Valid) throw new LiveFailure("scope");
            lastFrame=null;
            Interlocked.Increment(ref revision);
            return ((RemoteSurface)live).AppKey(id,key,value,confirm ?? LocalAction);
        }

        internal AppOverview Overview(string layout,int offset,Func<bool> confirm=null)
        {
            if (Kind!=SpaceKind.Application || !Valid) throw new LiveFailure("scope");
            return ((RemoteSurface)live).Overview(layout,offset,confirm);
        }

        internal Map[] AppWindows()
        {
            if (Kind != SpaceKind.Application || !Valid) throw new LiveFailure("unsupported");
            var windows=((RemoteSurface)live).Windows();
            if (!windows.Any(item=>Equals(item["selected"],true))) lastFrame=null;
            return windows;
        }

        private bool LocalAction() { return Valid; }

        internal void SelectAppWindow(string id,Func<bool> confirm=null)
        {
            if (Kind != SpaceKind.Application || !Valid) throw new LiveFailure("unsupported");
            lastFrame = null;
            Interlocked.Increment(ref revision);
            ((RemoteSurface)live).SelectWindow(id,confirm ?? LocalAction);
        }

        internal Map Inspect(int offset)
        {
            if (shared != null) return shared.Inspect(offset);
            if (!IsLive || !Valid) throw new LiveFailure("unsupported");
            var result = live.Inspect(offset);
            if ((Available & Rights.Interact) == 0) { result["controls"] = new object[0]; result.Remove("layout"); }
            return result;
        }

        internal void Act(string id, string action, string value,Func<bool> confirm=null)
        {
            if ((!IsLive && shared == null) || !Valid || (Available & Rights.Interact) == 0) throw new LiveFailure("unsupported");
            lastFrame = null;
            Interlocked.Increment(ref revision);
            if (shared != null) { shared.Act(id, action, value, confirm ?? LocalAction); return; }
            var remote=live as RemoteSurface;
            if (remote!=null) remote.Act(id,action,value,confirm ?? LocalAction);
            else ((WebSurface)live).Act(id,action,value,confirm ?? LocalAction);
        }

        // Source bytes must be interpreted as reviewed. A declaration on
        // either of the first two physical lines can override Python's UTF-8.
        internal static LabProgram ProjectProgram(string code,string input)
        {
            var item=new LabProgram(code,input);
            foreach (var line in code.Split('\n').Take(2))
            {
                if (!line.TrimStart(' ','\t').StartsWith("#",StringComparison.Ordinal)) continue;
                foreach (System.Text.RegularExpressions.Match match in
                    System.Text.RegularExpressions.Regex.Matches(line,@"coding[=:][ \t]*([a-zA-Z0-9_.-]+)"))
                {
                    string encoding=match.Groups[1].Value.Replace("_","-").ToLowerInvariant();
                    if (encoding!="utf-8" && encoding!="utf8")
                        throw new InvalidOperationException("请删除 Python 源码开头的其他编码声明。练习只运行 UTF-8。");
                }
            }
            return item;
        }

        internal LabProgram SavedProject(Func<bool> confirm)
        {
            if (!PythonProject || !Valid || confirm == null) throw new LiveFailure("scope");
            var saved = ((RemoteSurface)live).ProjectSnapshot(confirm);
            return ProjectProgram((string)saved["code"], (string)saved["stdin"]);
        }

        internal Rights Required(string operation)
        {
            switch (operation)
            {
                case "submit_program": return Programs != null ? Available & Rights.Execute : Rights.None;
                case "get_run_result": return Programs != null ? Rights.Read : Rights.None;
                case "read_lab_input": return Lab != null ? Rights.Read : Rights.None;
                case "create_report": return Lab != null ? Rights.Write : Rights.None;
                case "list_windows": case "capture_window": return Kind == SpaceKind.Window ? Rights.View : Rights.None;
                case "capture_workspace": return IsLive || Kind == SpaceKind.Reader || Kind == SpaceKind.Note ? Rights.View : Rights.None;
                case "list_app_windows": case "select_app_window": return Kind == SpaceKind.Application ? Rights.Read : Rights.None;
                case "capture_app_overview": return Kind == SpaceKind.Application ? Rights.View : Rights.None;
                case "list_app_commands": case "invoke_app_command": return Kind==SpaceKind.Application ? Available & Rights.Menu : Rights.None;
                case "list_key_targets": case "app_key": return Kind == SpaceKind.Application ? Available & Rights.Keyboard : Rights.None;
                case "press_app_control": return Kind==SpaceKind.Application ? Available & Rights.Press : Rights.None;
                case "app_pointer": return Kind == SpaceKind.Application ? Available & Rights.Pointer : Rights.None;
                case "inspect_controls": return IsLive || shared != null ? Rights.Read : Rights.None;
                case "set_control_text": case "invoke_control": return (IsLive || shared != null) && (Available & Rights.Interact) != 0 ? Rights.Interact : Rights.None;
                case "read_note": return Kind == SpaceKind.Note ? Rights.Read : Rights.None;
                case "update_note": return Kind == SpaceKind.Note ? Rights.Write : Rights.None;
                case "list_files": case "read_file": return Kind == SpaceKind.Files ? Rights.Read : Rights.None;
                case "write_output": return Kind == SpaceKind.Files ? Rights.Write : Rights.None;
                case "list_pages": case "read_page": return Kind == SpaceKind.Reader || Kind == SpaceKind.Browser ? Rights.Read : Rights.None;
                case "open_page": case "scroll_page": return Kind == SpaceKind.Reader || Kind == SpaceKind.Browser ? Rights.Navigate : Rights.None;
                case "stop_workspace": return Rights.Stop;
                default: return Rights.None;
            }
        }

        internal object Perform(string operation, Map args, CancellationToken cancel = default(CancellationToken),Func<bool> confirm=null)
        {
            switch (operation)
            {
                case "read_lab_input": return Lab.Read((int)args["offset"]);
                case "list_app_windows": return Wire.Success(new { windows = AppWindows() });
                case "select_app_window":
                    SelectAppWindow((string)args["window_id"],confirm);
                    return Wire.Success(new { selected = true });
                case "capture_app_overview": return Overview((string)args["layout"],(int)args["offset"],confirm).ForClient();
                case "list_app_commands": return Wire.Success(new { commands=MenuCommands() });
                case "invoke_app_command":
                    InvokeMenu((string)args["command_id"],confirm);
                    return Wire.Success(new { queued=true, verified=false, verify="Check application state or new dialogs. Do not replay." });
                case "list_key_targets": return Wire.Success(new { targets=KeyTargets() });
                case "app_key":
                    bool verified=AppKey((string)args["target_id"],(string)args["key"],(string)args["value"],confirm);
                    return Wire.Success(new { delivered=true, verified, verify=verified ?
                        "Verified edit or selection. Re-read before continuing." : "Message delivered only. Inspect again. Do not repeat on uncertainty." });
                case "app_pointer":
                    Pointer((string)args["frame_id"],(string)args["gesture"],(int)args["x"],(int)args["y"],(int)args["to_x"],(int)args["to_y"],confirm);
                    return Wire.Success(new { delivered = true, verify = "Read or capture the window again. Never repeat an uncertain action." });
                case "inspect_controls": return Wire.Success(Inspect((int)args["offset"]));
                case "press_app_control":
                    if (!AgentApp || (Available & Rights.Press)==0 || confirm==null) throw new LiveFailure("unsupported");
                    Act((string)args["control_id"],"press","",confirm);
                    return Wire.Success(new { delivered=true,verified=false,verify="Read controls again and check the other tools. Do not repeat." });
                case "invoke_control": case "set_control_text":
                    bool button = operation == "invoke_control";
                    Act((string)args["control_id"], button ? "invoke" : "set_text", button ? "" : (string)args["value"],confirm);
                    return Wire.Success(new { delivered = true, verify = "Inspect again to confirm the result. Do not repeat on uncertainty." });
                case "read_note": return IsAgent ? agent.ReadNote(title, body) : Wire.Success(new { title, body });
                case "update_note":
                    SetNote((string)args["title"], (string)args["body"]);
                    return Wire.Success(new { updated = true });
                case "list_files": return Wire.Success(new { inputs, outputs });
                case "read_file": return Wire.Success(new { text = ReadFile((string)args["name"], (string)args["source"] == "output") });
                case "write_output":
                    WriteOutput((string)args["name"], (string)args["text"]);
                    return Wire.Success(new { staged = true, exported = false });
                case "list_pages":
                    return Wire.Success(new { current = Page, pages = Enumerable.Range(0, PageCount)
                        .Select(i => new { page = i + 1, site = Site(i) }).ToArray() });
                case "read_page":
                    if (Kind == SpaceKind.Browser)
                    {
                        var content = Inspect((int)args["offset"]);
                        content.Remove("controls");
                        return Wire.Success(content);
                    }
                    int? nextOffset;
                    string text = ReadChunk((int)args["offset"], out nextOffset);
                    return Wire.Success(new { page = Page, text, truncated = Truncated, nextOffset });
                case "open_page":
                    ShowPage((int)args["page"], cancel,confirm);
                    return Wire.Success(new { opened = true });
                case "scroll_page":
                    bool changed = Scroll((int)args["percent"],confirm);
                    return Wire.Success(new { changed, position = Position, scrollable = Scrollable });
                default: throw new InvalidOperationException("此任务不支持该操作。");
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref closed, 1) != 0) return;
            lastFrame = null;
            LastProject = null;
            if (projectReview != null) { projectReview.ResetGrant(); projectReview.Latest = null; }
            backend.Dispose();
            if (note != null && note.Status != "已停止") throw new InvalidOperationException("后台桌面清理待确认。");
        }
    }
}
