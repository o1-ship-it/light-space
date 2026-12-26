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
    internal enum SpaceKind { Note, Files, Window, Reader, Browser, Application }

    [Flags]
    internal enum Rights { None = 0, View = 1, Read = 2, Write = 4, Navigate = 8, Stop = 16, Interact = 32 }

    internal sealed class Options
    {
        internal SpaceKind Kind;
        internal bool UseAgent;
        internal string Engine;
        internal string Program;
        // Set only by the trusted agent entry point, never decoded from MCP.
        internal string FileDesktop;
        internal bool TextOnly;
        internal KeyValuePair<string, byte[]>[] Snapshots;
        internal int Minutes = 15;
        internal string Folder;
        internal bool SampleFiles, AllowOutputs;
        internal WindowTarget Target;
        internal string[] Pages = new string[0];
        internal bool UseLocalProxy;
        internal bool ShareLocalProxy;
        internal System.Net.IPEndPoint ApprovedRoute;
        internal string NoteTitle = "本周计划";
        internal string NoteBody = "周一   整理资料，列出待确认的问题\r\n周三   与同伴核对进展，补齐关键数据\r\n周五   完成初稿，留出时间复核";
    }

    internal sealed class Frame
    {
        internal readonly byte[] Png;
        internal readonly int Width, Height;
        internal readonly string Source, Quality;
        internal readonly DateTime At = DateTime.UtcNow;

        internal Frame(Bitmap bitmap, string source, string quality)
        {
            Width = bitmap.Width;
            Height = bitmap.Height;
            Source = source;
            Quality = quality;
            using (var stream = new MemoryStream())
            {
                bitmap.Save(stream, ImageFormat.Png);
                Png = stream.ToArray();
            }
        }

        internal object ForClient()
        {
            if (Png.Length > 8 * 1024 * 1024) throw new InvalidOperationException("该帧超过 8 MiB 传输上限。");
            return Wire.Image(Png, new { source = Source, quality = Quality, width = Width, height = Height, capturedUtc = At.ToString("o") });
        }
    }

    // Created by a human action. No launch command, raw path, or free-form URL is accepted by the bridge.
    internal sealed class Workspace : IDisposable
    {
        internal readonly string Id = Guid.NewGuid().ToString("N");
        internal readonly SpaceKind Kind;
        internal readonly Rights Available;
        internal readonly string Description;
        internal readonly string Scope;
        private readonly AgentTask agent;
        private readonly DesktopTask note;
        private readonly FileTask files;
        private readonly BrowserTask reader;
        private readonly WindowLease window;
        private readonly ILiveSurface live;
        private readonly string[] sites;
        private volatile int liveIndex, livePosition;
        private readonly bool firefox;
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
        internal bool IsAgent { get { return agent != null || firefox; } }
        internal bool IsLive { get { return live != null; } }
        internal string ExecutionIdentity { get { return IsAgent ? "light_space_agent" : "current_user"; } }
        internal int PageCount { get { return sites != null ? sites.Length : agent != null ? agent.Count : note != null ? note.PageCount : reader != null ? reader.Count : 1; } }
        internal int Page { get { return IsLive ? liveIndex + 1 : IsAgent ? agent.Page : note != null ? note.Page : reader != null ? reader.Current + 1 : 1; } }
        internal string Mode { get { return Kind.ToString().ToLowerInvariant(); } }
        internal int Revision { get { return Volatile.Read(ref revision); } }
        internal int Position { get { return IsLive ? livePosition : IsAgent ? agent.Position : reader == null ? 0 : reader.Position; } }
        internal bool Scrollable { get { return Kind == SpaceKind.Browser || (agent != null ? agent.Scrollable : reader != null && reader.Scrollable); } }
        internal bool Truncated { get { return agent != null ? agent.Truncated : reader != null && reader.Truncated; } }
        internal bool Valid { get { return Volatile.Read(ref closed) == 0 && (live == null || live.Valid) && (agent == null || agent.IsValid) && (window == null || window.IsValid) &&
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
                default: return "后台便笺";
            }
        }

        internal Workspace(Options options, CancellationToken startup = default(CancellationToken))
        {
            Kind = options.Kind;
            Available = Rights.Stop;
            try
            {
                if (Kind == SpaceKind.Browser || Kind == SpaceKind.Application)
                {
                    if (options.Target != null || options.Folder != null || options.Snapshots != null || options.ApprovedRoute != null ||
                        options.FileDesktop != null || options.UseLocalProxy || options.Pages == null)
                        throw new LiveFailure("scope");
                    Available |= Rights.View | Rights.Read;
                    if (Kind == SpaceKind.Browser)
                    {
                        Engine = options.Engine;
                        firefox = Engine == "firefox";
                        if (firefox != options.UseAgent || !firefox && Engine != "chrome" && Engine != "edge" ||
                            options.Program != null || options.Pages.Length > 8) throw new LiveFailure("scope");
                        var addresses = (string[])options.Pages.Clone();
                        sites = addresses.Length == 0 ? new[] { "离线实验页" } :
                            Array.ConvertAll(addresses, address => BrowserTask.Validate(address).IdnHost);
                        var endpoint = options.ShareLocalProxy ? BrowserTask.SelectRoute(addresses, BrowserTask.LocalRoute()) : null;
                        Scope = String.Join("、", sites.Distinct());
                        Available |= Rights.Interact | Rights.Navigate;
                        Description = (firefox ? "独立账户 · Firefox" : Engine == "chrome" ? "当前账户 · Chrome" : "当前账户 · Edge") +
                            (addresses.Length == 0 ? " · 离线实验页" : endpoint == null ? " · 已选站点" : " · 本机代理");
                        live = firefox ? (ILiveSurface)new RemoteSurface(addresses, endpoint, startup)
                            : new WebSurface(Engine, null, addresses, endpoint, startup);
                    }
                    else
                    {
                        if (options.UseAgent || options.Pages.Length != 0 || options.ShareLocalProxy || options.Engine != null ||
                            String.IsNullOrEmpty(options.Program)) throw new LiveFailure("scope");
                        Scope = ApplicationChannel.Label(options.Program);
                        Description = "当前账户 · 后台桌面 · " + Scope;
                        Engine = "win32";
                        if (options.Program != ApplicationChannel.FontSample) Available |= Rights.Interact;
                        live = new RemoteSurface(options.Program, startup);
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
                        window = WindowLease.Open(options.Target);
                        backend = window;
                        Available |= Rights.View;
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

        internal void ShowPage(int page, CancellationToken cancel = default(CancellationToken))
        {
            if (Kind == SpaceKind.Browser)
            {
                if (page < 1 || page > PageCount) throw new LiveFailure("scope");
                cancel.ThrowIfCancellationRequested();
                lastFrame = null;
                live.Open(page - 1);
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

        internal bool Scroll(int percent)
        {
            bool changed;
            if (IsLive)
            {
                int old = livePosition;
                livePosition = live.Scroll(percent);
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

        internal Frame Capture()
        {
            if (closed != 0) throw new ObjectDisposedException("Workspace");
            lastFrame = null;
            Frame frame;
            if (IsLive)
            {
                using (Bitmap image = live.Capture())
                    frame = new Frame(image, Engine == "win32" ? "后台应用" : Engine == "firefox" ? "Firefox" : Engine == "chrome" ? "Chrome" : "Edge",
                        Kind == SpaceKind.Browser ? "网页视口" : "PrintWindow · 有效像素");
            }
            else if (IsAgent) frame = agent.Capture();
            else if (window != null)
            {
                using (Bitmap image = window.Capture())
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
            lastFrame = frame;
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

        internal Map Inspect(int offset)
        {
            if (!IsLive || !Valid) throw new LiveFailure("unsupported");
            var result = live.Inspect(offset);
            if ((Available & Rights.Interact) == 0) result["controls"] = new object[0];
            return result;
        }

        internal void Act(string id, string action, string value)
        {
            if (!IsLive || !Valid || (Available & Rights.Interact) == 0) throw new LiveFailure("unsupported");
            lastFrame = null;
            Interlocked.Increment(ref revision);
            live.Act(id, action, value);
        }

        internal Rights Required(string operation)
        {
            switch (operation)
            {
                case "list_windows": case "capture_window": return Kind == SpaceKind.Window ? Rights.View : Rights.None;
                case "capture_workspace": return IsLive || Kind == SpaceKind.Reader || Kind == SpaceKind.Note ? Rights.View : Rights.None;
                case "inspect_controls": return IsLive ? Rights.Read : Rights.None;
                case "set_control_text": case "invoke_control": return IsLive && (Available & Rights.Interact) != 0 ? Rights.Interact : Rights.None;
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

        internal object Perform(string operation, Map args, CancellationToken cancel = default(CancellationToken))
        {
            switch (operation)
            {
                case "capture_window": case "capture_workspace": return Capture().ForClient();
                case "inspect_controls": return Wire.Success(Inspect((int)args["offset"]));
                case "invoke_control": case "set_control_text":
                    bool button = operation == "invoke_control";
                    Act((string)args["control_id"], button ? "invoke" : "set_text", button ? "" : (string)args["value"]);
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
                    ShowPage((int)args["page"], cancel);
                    return Wire.Success(new { opened = true });
                case "scroll_page":
                    bool changed = Scroll((int)args["percent"]);
                    return Wire.Success(new { changed, position = Position, scrollable = Scrollable });
                default: throw new InvalidOperationException("此任务不支持该操作。");
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref closed, 1) != 0) return;
            lastFrame = null;
            backend.Dispose();
            if (note != null && note.Status != "已停止") throw new InvalidOperationException("后台桌面清理待确认。");
        }
    }
}
