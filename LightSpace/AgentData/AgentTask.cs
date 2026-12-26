using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // The host holds approvals and local selections. Only the verified agent executes
    // task operations. All returned sizes, names and state are constrained locally.
    internal sealed class AgentTask : IDisposable
    {
        private readonly AgentChannel channel;
        private readonly object gate = new object();
        private readonly SpaceKind kind;
        private readonly bool writable;
        private readonly Dictionary<string, byte[]> source = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, byte[]> staged = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        private int outputBytes;
        private int closed;
        private volatile bool failed;
        internal readonly string[] Sites = new string[0];
        internal readonly string[] Inputs = new string[0];
        internal volatile int Page, Count, Position;
        internal volatile bool Scrollable, Truncated;
        internal bool IsValid { get { return Volatile.Read(ref closed) == 0 && !failed && channel.IsValid; } }

        internal AgentTask(Options options, CancellationToken startup)
        {
            kind = options.Kind;
            if (options.Target != null || kind == SpaceKind.Window || options.Snapshots != null)
                throw new InvalidOperationException("独立账户不能使用本机窗口或接收另一个任务。");
            if (options.UseLocalProxy || options.ApprovedRoute != null || options.ShareLocalProxy && kind != SpaceKind.Reader)
                throw new InvalidOperationException("独立账户不继承当前用户的网络设置。");
            var start = new Map();
            switch (kind)
            {
                case SpaceKind.Note:
                    if (String.IsNullOrWhiteSpace(options.NoteTitle)) throw new ArgumentException("请填写标题。");
                    DesktopNative.ValidateNote(options.NoteTitle, options.NoteBody);
                    start["op"] = "note";
                    start["title"] = options.NoteTitle;
                    start["body"] = options.NoteBody;
                    break;
                case SpaceKind.Files:
                    writable = options.AllowOutputs;
                    start["op"] = "files";
                    start["writable"] = writable;
                    break;
                case SpaceKind.Reader:
                    if (options.Pages == null || options.Pages.Length > 8) throw new ArgumentException("每次最多打开 8 份资料。");
                    var pages = (string[])options.Pages.Clone();
                    Sites = pages.Length == 0 ? new[] { "离线示例", "离线示例" } :
                        Array.ConvertAll(pages, address => BrowserTask.Validate(address).IdnHost);
                    start["op"] = "reader";
                    start["pages"] = pages;
                    if (options.ShareLocalProxy)
                    {
                        var endpoint = BrowserTask.SelectRoute(pages, BrowserTask.LocalRoute());
                        start["loopbackPort"] = endpoint.Port;
                        start["ipv6"] = endpoint.Address.Equals(System.Net.IPAddress.IPv6Loopback);
                    }
                    break;
                default: throw new ArgumentException("未知任务类型。");
            }

            startup.ThrowIfCancellationRequested();
            channel = new AgentChannel(startup, kind == SpaceKind.Files);
            try
            {
                if (kind == SpaceKind.Files)
                {
                    var files = new List<Map>();
                    int total = 0;
                    var inputs = options.SampleFiles ? Workspace.Samples() : Snapshot(options.Folder, startup);
                    foreach (var item in inputs)
                    {
                        startup.ThrowIfCancellationRequested();
                        AgentProtocol.CheckTextFile(item.Value);
                        total += item.Value.Length;
                        if (files.Count == FileWire.MaxFiles || total > FileWire.MaxTotal) throw new FileRequestException(FileResult.Size);
                        if (source.ContainsKey(item.Key)) throw new FileGrantException("文件名仅大小写不同，请先区分名称。");
                        files.Add(new Map { { "name", item.Key }, { "data", Convert.ToBase64String(item.Value) } });
                        // FileTask strips one UTF-8 BOM on input reads.
                        var bytes = item.Value;
                        bool bom = bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf;
                        source.Add(item.Key, DesktopNative.Digest(bom ? bytes.Skip(3).ToArray() : bytes));
                    }
                    Inputs = files.Select(item => (string)item["name"]).ToArray();
                    start["inputs"] = files.ToArray();
                }
                Call(start, startup);
            }
            catch { channel.Dispose(); throw; }
        }

        // Snapshot only checked handles under the folder selected by the user. Do
        // not change its ACL, flatten links, or pass the host path to the agent.
        private static IEnumerable<KeyValuePair<string, byte[]>> Snapshot(string path, CancellationToken startup)
        {
            if (path == null) yield break;
            int count = 0, total = 0;
            using (var folder = new AuthorizedFolder(path))
                foreach (string name in folder.InputNames())
                {
                    startup.ThrowIfCancellationRequested();
                    if (++count > FileWire.MaxFiles) throw new FileRequestException(FileResult.Size);
                    int size;
                    byte[] data;
                    using (var handle = folder.OpenInput(name, out size))
                    using (var input = new FileStream(handle, FileAccess.Read))
                    using (var reader = new BinaryReader(input))
                    {
                        total += size;
                        if (total > FileWire.MaxTotal) throw new FileRequestException(FileResult.Size);
                        data = reader.ReadBytes(size);
                        if (data.Length != size || input.ReadByte() != -1) throw new FileRequestException(FileResult.IO);
                    }
                    yield return new KeyValuePair<string, byte[]>(name, data);
                }
        }

        private void CheckActive()
        {
            if (!IsValid) throw new InvalidOperationException("独立账户任务已停止，请重新启动。");
        }

        private Exception Fault()
        {
            failed = true;
            return new InvalidOperationException("独立任务返回的数据校验失败，已停止访问。");
        }

        private Exception Denied(string error)
        {
            if (kind == SpaceKind.Reader && error != null && error.StartsWith("reader.", StringComparison.Ordinal))
                return new ReaderFailure(error.Substring(7));
            switch (error)
            {
                case "file.Size": return new FileRequestException(FileResult.Size);
                case "file.Text": return new FileRequestException(FileResult.Text);
                case "file.Denied": return new FileRequestException(FileResult.Denied);
                case "file.Security": return new FileRequestException(FileResult.Security);
                case "files": return new FileGrantException("无法处理文件。请检查文件名、权限和独立账户执行器。");
                case "timeout": return new InvalidOperationException("独立账户操作超时，请检查本机任务。");
                case "start": return new InvalidOperationException(kind == SpaceKind.Reader ?
                    "独立账户静态阅读器启动失败，请检查网址和网络授权。可先留空试用离线示例。" :
                    "独立账户执行器启动失败，请检查本机任务和程序组件。");
                case "operation": return new InvalidOperationException("独立账户未能完成此操作，请核对任务范围和输入。");
                case "closed": failed = true; return new InvalidOperationException("独立任务的子进程已退出。");
                default: return Fault();
            }
        }

        private Map Call(Map args, CancellationToken cancel = default(CancellationToken))
        {
            lock (gate)
            {
                CheckActive();
                var reply = channel.Call(args, cancel);
                if (Equals(Wire.Field(reply, "ok"), false)) throw Denied(Wire.Field(reply, "error") as string);
                CheckActive();
                try
                {
                    AgentProtocol.Check(AgentProtocol.Flag(reply["ok"]));
                    if (Equals(Wire.Field(reply, "pending"), true))
                    {
                        AgentProtocol.Check(kind == SpaceKind.Reader &&
                            (Equals(args["op"], "reader_open") || Equals(args["op"], "reader_wait")));
                        return reply;
                    }
                    int count = AgentProtocol.Number(reply["count"], 1, DesktopNative.MaxBody + 1);
                    if (kind != SpaceKind.Note) AgentProtocol.Check(count == Math.Max(1, Sites.Length));
                    int page = AgentProtocol.Number(reply["page"], 1, count);
                    if (args.ContainsKey("page") && (int)args["page"] > 0) AgentProtocol.Check((int)args["page"] == page);
                    int position = AgentProtocol.Number(reply["percent"], 0, 100);
                    bool scrollable = AgentProtocol.Flag(reply["scrollable"]);
                    bool truncated = AgentProtocol.Flag(reply["truncated"]);
                    if (kind != SpaceKind.Reader) AgentProtocol.Check(position == 0 && !scrollable && !truncated);
                    Count = count;
                    Page = page;
                    Position = position;
                    Scrollable = scrollable;
                    Truncated = truncated;
                    return reply;
                }
                catch { throw Fault(); }
            }
        }

        internal void SetNote(string title, string body)
        {
            DesktopNative.ValidateNote(title, body);
            Call(new Map { { "op", "note_set" }, { "title", title }, { "body", body } });
        }

        internal object ReadNote(string title, string body)
        {
            var result = Call(new Map { { "op", "note_read" } });
            if (!Equals(Wire.Field(result, "title"), title) || !Equals(Wire.Field(result, "body"), body)) throw Fault();
            return Wire.Success(new { title, body });
        }

        internal string ReadFile(string name, bool output)
        {
            AuthorizedFolder.ValidateName(name);
            byte[] digest;
            if (!(output ? staged : source).TryGetValue(name, out digest))
                throw new FileGrantException("文件不在本次任务的授权范围内。");
            var result = Call(new Map { { "op", "file_read" }, { "name", name }, { "output", output } });
            try
            {
                string value = AgentProtocol.Text(result["text"], FileWire.MaxBytes);
                byte[] data = FileWire.Utf8.GetBytes(value);
                AgentProtocol.Check(data.Length <= FileWire.MaxBytes && DesktopNative.Digest(data).SequenceEqual(digest));
                return value;
            }
            catch { throw Fault(); }
        }

        internal void WriteOutput(string name, string text)
        {
            if (!writable) throw new FileRequestException(FileResult.Denied);
            AuthorizedFolder.ValidateName(name);
            if (staged.ContainsKey(name)) throw new FileGrantException("已有同名结果，请使用新的文件名。");
            if (text == null) throw new FileRequestException(FileResult.Text);
            if (text.Length > FileWire.MaxBytes || staged.Count == FileWire.MaxFiles) throw new FileRequestException(FileResult.Size);
            byte[] data = FileWire.Utf8.GetBytes(text);
            AgentProtocol.CheckTextFile(data);
            if (outputBytes + data.Length > FileWire.MaxTotal) throw new FileRequestException(FileResult.Size);
            Call(new Map { { "op", "file_put" }, { "name", name }, { "text", text } });
            staged.Add(name, DesktopNative.Digest(data));
            outputBytes += data.Length;
        }

        // The reviewed bytes are checked against the original result before the host
        // creates a fresh file. The destination is never sent across the channel.
        internal void Export(string name, string path)
        {
            byte[] data = FileWire.Utf8.GetBytes(ReadFile(name, true));
            using (var folder = new AuthorizedFolder(Path.GetDirectoryName(path)))
                folder.ExportNew(Path.GetFileName(path), delegate(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
                {
                    CheckActive();
                    using (var stream = new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle(
                        handle.DangerousGetHandle(), false), FileAccess.Write))
                    {
                        stream.Write(data, 0, data.Length);
                        stream.Flush(true);
                    }
                    GC.KeepAlive(handle);
                    CheckActive();
                });
        }

        internal Frame Capture(int page = 0)
        {
            var result = Call(new Map { { "op", "frame" }, { "page", page } });
            try { return AgentProtocol.Unpack(kind, result["pixels"], Truncated); }
            catch { throw Fault(); }
        }

        internal void Open(int page, CancellationToken cancel)
        {
            if (page < 1 || page > Count) throw new ArgumentException("页码超出授权范围。");
            lock (gate)
            {
                // Cancelling the transport would destroy the whole task. Pass the
                // cancellation to the in-flight lookup instead, never to a new page.
                cancel.ThrowIfCancellationRequested();
                var clock = Stopwatch.StartNew();
                var result = Call(new Map { { "op", "reader_open" }, { "page", page } });
                while (Equals(Wire.Field(result, "pending"), true))
                {
                    if (clock.ElapsedMilliseconds > 28000) throw Fault();
                    result = Call(new Map { { "op", "reader_wait" }, { "cancel", cancel.IsCancellationRequested } });
                }
                if (Equals(Wire.Field(result, "cancelled"), true)) throw new OperationCanceledException(cancel);
                if (Page != page) throw Fault();
            }
        }

        internal bool Scroll(int percent)
        {
            var result = Call(new Map { { "op", "reader_scroll" }, { "percent", percent } });
            if (!(Wire.Field(result, "changed") is bool)) throw Fault();
            return (bool)result["changed"];
        }

        internal string ReadChunk(int offset, out int? next)
        {
            var result = Call(new Map { { "op", "reader_read" }, { "offset", offset } });
            try
            {
                string text = AgentProtocol.Text(result["text"], 12000);
                next = result["next"] == null ? (int?)null : AgentProtocol.Number(result["next"], offset + 1, 500000);
                AgentProtocol.Check(!next.HasValue || next == offset + text.Length);
                return text;
            }
            catch { throw Fault(); }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref closed, 1) != 0) return;
            try
            {
                // Never wait for in-flight reads or network fetches before interrupting
                // their job. When idle allow the backend to release its own resources.
                if (Monitor.TryEnter(gate))
                {
                    try
                    {
                        if (!failed && channel.IsValid)
                            using (var limit = new CancellationTokenSource(6500))
                            {
                                var result = channel.Call(new Map { { "op", "close" } }, limit.Token);
                                if (!Equals(Wire.Field(result, "ok"), true))
                                    throw new InvalidOperationException("独立任务未确认清理。");
                            }
                    }
                    finally { Monitor.Exit(gate); }
                }
            }
            finally { channel.Dispose(); }
        }
    }
}
