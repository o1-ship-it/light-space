using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // Runs only in the verified agent process. This is a finite task protocol, not
    // a second MCP endpoint. A channel owns one backend and cannot change its kind.
    internal static class AgentService
    {
        internal static void Run(Stream stream, string desktop = null)
        {
            Workspace current = null;
            Timer health = null;
            int ending = 0;
            var article = new ArticleOpen();
            try
            {
                while (true)
                {
                    Map request;
                    try { request = Wire.Decode(Wire.Read(stream, Wire.MaxReply)); }
                    catch (EndOfStreamException) { return; }
                    catch (ObjectDisposedException) { return; }
                    catch (IOException) { return; }
                    var op = Wire.Field(request, "op") as string;
                    if (current == null && op == "application" && desktop != null)
                    {
                        ApplicationJob.Serve(stream, request, desktop);
                        return;
                    }
                    if (current == null && op == "lab" && desktop != null)
                    {
                        LabService.Serve(stream, request, desktop);
                        return;
                    }
                    if (current == null && BrowserEngines.Independent(op) && desktop != null)
                    {
                        LiveServer.IndependentBrowser(stream, request, desktop);
                        return;
                    }
                    Map reply;
                    bool closing = op == "close";
                    try
                    {
                        if (closing)
                        {
                            AgentProtocol.Keys(request, "op");
                            Interlocked.Exchange(ref ending, 1);
                            if (health != null) health.Dispose();
                            article.Dispose();
                            if (current != null) current.Dispose();
                            reply = new Map { { "ok", true } };
                        }
                        else
                        {
                            if (current == null)
                            {
                                current = Start(op, request, desktop);
                                var task = current;
                                // A dead renderer or file worker must also invalidate an idle
                                // channel, even when the manager is not polling for content.
                                health = new Timer(delegate
                                {
                                    // Timer.Dispose alone does not cancel a queued callback.
                                    // In particular, allow the final close acknowledgement.
                                    if (!task.Valid && Volatile.Read(ref ending) == 0)
                                    {
                                        try { stream.Dispose(); }
                                        catch (IOException) { }
                                    }
                                }, null, 500, 500);
                                reply = new Map();
                            }
                            else reply = Execute(current, op, request, article);
                            AgentProtocol.Check(current.Valid);
                            reply["ok"] = true;
                            if (!article.Pending)
                            {
                                reply["page"] = current.Page;
                                reply["count"] = current.PageCount;
                                reply["percent"] = current.Position;
                                reply["scrollable"] = current.Scrollable;
                                reply["truncated"] = current.Truncated;
                            }
                        }
                    }
                    catch (Exception error)
                    {
                        // Do not forward exception text, paths, URLs or setup details.
                        var file = error as FileRequestException;
                        var reader = error as ReaderFailure;
                        reply = new Map { { "ok", false }, { "error", closing ? "cleanup" :
                            reader != null ? "reader." + reader.Reason :
                            file != null ? "file." + file.Reason : error is FileGrantException ? "files" :
                            error is TimeoutException ? "timeout" : current == null ? "start" :
                            !current.Valid ? "closed" : "operation" } };
                    }
                    Wire.Write(stream, Wire.Encode(reply), Wire.MaxReply);
                    if (closing || current == null || !current.Valid) return;
                }
            }
            finally
            {
                Interlocked.Exchange(ref ending, 1);
                if (health != null) health.Dispose();
                article.Dispose();
                if (current != null) current.Dispose();
            }
        }

        private static Workspace Start(string op, Map request, string desktop)
        {
            // Construct a fresh local Options with only the whitelisted fields.
            // No incoming host path, arbitrary proxy, window, token or recursive agent setting.
            switch (op)
            {
                case "note":
                    AgentProtocol.Keys(request, "op", "title", "body");
                    return new Workspace(new Options {
                        Kind = SpaceKind.Note, NoteTitle = AgentProtocol.Text(request["title"], DesktopNative.MaxTitle),
                        NoteBody = AgentProtocol.Text(request["body"], DesktopNative.MaxBody) });
                case "reader":
                    System.Net.IPEndPoint route = null;
                    if (request.ContainsKey("loopbackPort"))
                    {
                        AgentProtocol.Keys(request, "op", "pages", "loopbackPort", "ipv6");
                        route = new System.Net.IPEndPoint(AgentProtocol.Flag(request["ipv6"]) ?
                            System.Net.IPAddress.IPv6Loopback : System.Net.IPAddress.Loopback,
                            AgentProtocol.Number(request["loopbackPort"], 1, 65535));
                    }
                    else AgentProtocol.Keys(request, "op", "pages");
                    return new Workspace(new Options {
                        Kind = SpaceKind.Reader, TextOnly = true, ApprovedRoute = route, Pages = Array.ConvertAll(AgentProtocol.Items(request["pages"], 8),
                            x => AgentProtocol.Text(x, 2048)) });
                case "files":
                    AgentProtocol.Keys(request, "op", "inputs", "writable");
                    var entries = AgentProtocol.Items(request["inputs"], FileWire.MaxFiles);
                    var files = new List<KeyValuePair<string, byte[]>>();
                    int total = 0;
                    foreach (object entry in entries)
                    {
                        var item = entry as Map;
                        AgentProtocol.Keys(item, "name", "data");
                        string name = AgentProtocol.Text(item["name"], 128);
                        AuthorizedFolder.ValidateName(name);
                        byte[] data = AgentProtocol.Bytes(item["data"], FileWire.MaxBytes);
                        AgentProtocol.CheckTextFile(data);
                        total += data.Length;
                        if (total > FileWire.MaxTotal) throw new FileRequestException(FileResult.Size);
                        files.Add(new KeyValuePair<string, byte[]>(name, data));
                    }
                    // The desktop name is from the verified launch, not the wire.
                    return new Workspace(new Options { Kind = SpaceKind.Files, Snapshots = files.ToArray(), FileDesktop = desktop,
                        AllowOutputs = AgentProtocol.Flag(request["writable"]) });
                default: throw new InvalidDataException();
            }
        }

        // Only opening an approved article can block on the network. Keep that
        // call interruptible without terminating the user's whole reader on pause.
        private sealed class ArticleOpen : IDisposable
        {
            private Task work;
            private CancellationTokenSource stop;
            internal bool Pending { get { return work != null; } }

            internal void Begin(Workspace task, int page)
            {
                stop = new CancellationTokenSource();
                var token = stop.Token;
                work = Task.Run(() => task.ShowPage(page, token));
            }

            internal void Step(bool cancel, Map result)
            {
                if (cancel) stop.Cancel();
                if (!((IAsyncResult)work).AsyncWaitHandle.WaitOne(100))
                {
                    result["pending"] = true;
                    return;
                }
                try { work.GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { result["cancelled"] = true; }
                finally { Dispose(); }
            }

            public void Dispose()
            {
                if (work == null) return;
                var source = stop;
                source.Cancel();
                work.ContinueWith(t => { if (t.IsFaulted) t.Exception.Handle(e => true); source.Dispose(); t.Dispose(); },
                    TaskContinuationOptions.ExecuteSynchronously);
                work = null;
            }
        }

        private static Map Execute(Workspace task, string op, Map request, ArticleOpen article)
        {
            AgentProtocol.Check(task.Valid);
            AgentProtocol.Check(article.Pending == (op == "reader_wait"));
            var result = new Map();
            switch (op)
            {
                case "note_read":
                    AgentProtocol.Keys(request, "op");
                    AgentProtocol.Check(task.Kind == SpaceKind.Note);
                    result["title"] = task.Title;
                    result["body"] = task.Body;
                    break;
                case "note_set":
                    AgentProtocol.Keys(request, "op", "title", "body");
                    AgentProtocol.Check(task.Kind == SpaceKind.Note);
                    task.SetNote(AgentProtocol.Text(request["title"], DesktopNative.MaxTitle),
                        AgentProtocol.Text(request["body"], DesktopNative.MaxBody));
                    break;
                case "file_read":
                    AgentProtocol.Keys(request, "op", "name", "output");
                    AgentProtocol.Check(task.Kind == SpaceKind.Files);
                    string name = AgentProtocol.Text(request["name"], 128);
                    AuthorizedFolder.ValidateName(name);
                    result["text"] = task.ReadFile(name, AgentProtocol.Flag(request["output"]));
                    break;
                case "file_put":
                    AgentProtocol.Keys(request, "op", "name", "text");
                    AgentProtocol.Check(task.Kind == SpaceKind.Files);
                    task.WriteOutput(AgentProtocol.Text(request["name"], 128), AgentProtocol.Text(request["text"], FileWire.MaxBytes));
                    break;
                case "reader_open":
                    AgentProtocol.Keys(request, "op", "page");
                    AgentProtocol.Check(task.Kind == SpaceKind.Reader);
                    article.Begin(task, AgentProtocol.Number(request["page"], 1, task.PageCount));
                    article.Step(false, result);
                    break;
                case "reader_wait":
                    AgentProtocol.Keys(request, "op", "cancel");
                    article.Step(AgentProtocol.Flag(request["cancel"]), result);
                    break;
                case "reader_scroll":
                    AgentProtocol.Keys(request, "op", "percent");
                    AgentProtocol.Check(task.Kind == SpaceKind.Reader);
                    result["changed"] = task.Scroll(AgentProtocol.Number(request["percent"], 0, 100));
                    break;
                case "reader_read":
                    AgentProtocol.Keys(request, "op", "offset");
                    AgentProtocol.Check(task.Kind == SpaceKind.Reader);
                    int? next;
                    result["text"] = task.ReadChunk(AgentProtocol.Number(request["offset"], 0, 500000), out next);
                    result["next"] = next;
                    break;
                case "frame":
                    AgentProtocol.Keys(request, "op", "page");
                    AgentProtocol.Check(task.Kind == SpaceKind.Note || task.Kind == SpaceKind.Reader);
                    int page = AgentProtocol.Number(request["page"], 0, task.Kind == SpaceKind.Note ? task.PageCount : 0);
                    using (var image = task.AgentPicture(page))
                        result["pixels"] = AgentProtocol.Pack(task.Kind, image);
                    break;
                default: throw new InvalidDataException();
            }
            return result;
        }
    }
}
