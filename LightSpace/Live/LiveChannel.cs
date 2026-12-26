using System;
using System.IO;
using System.Drawing;
using System.Net;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // A task fixed at creation. No desktop, process, URL, handle, source code,
    // selector, command line or executable can be supplied by the MCP client.
    internal static class LiveServer
    {
        internal static void Firefox(Stream pipe, Map request, string desktop)
        {
            WebSurface web;
            try
            {
                bool proxy = request.ContainsKey("loopbackPort");
                if (proxy) AgentProtocol.Keys(request, "op", "pages", "loopbackPort", "ipv6");
                else AgentProtocol.Keys(request, "op", "pages");
                var pages = Array.ConvertAll(AgentProtocol.Items(request["pages"], 8), item => AgentProtocol.Text(item, 2048));
                var endpoint = proxy ? new IPEndPoint(AgentProtocol.Flag(request["ipv6"]) ?
                    IPAddress.IPv6Loopback : IPAddress.Loopback, AgentProtocol.Number(request["loopbackPort"], 1, 65535)) : null;
                web = new WebSurface("firefox", desktop, pages, endpoint);
            }
            catch (Exception error) { Fail(pipe, error, "launch"); return; }
            using (web) Serve(pipe, web);
        }

        internal static void Fail(Stream pipe, Exception error, string fallback)
        {
            var failure = error as LiveFailure;
            Wire.Write(pipe, Wire.Encode(new { ok = false, error = failure != null ? failure.Code : fallback }), Wire.MaxReply);
        }

        internal static void Serve(Stream pipe, ILiveSurface surface)
        {
            Wire.Write(pipe, Wire.Encode(new { ok = true }), Wire.MaxReply);
            int finishing = 0;
            using (var poll = new Timer(delegate
            {
                if (Volatile.Read(ref finishing) == 0 && !surface.Valid)
                    try { pipe.Dispose(); } catch (IOException) { }
            }, null, 500, 500))
            try
            {
                while (surface.Valid)
                {
                    Map request;
                    try { request = Wire.Decode(Wire.Read(pipe, 65536)); }
                    catch (IOException) { return; }
                    catch (ObjectDisposedException) { return; }
                    try
                    {
                        string name = Wire.Field(request, "op") as string;
                        if (name == "close")
                        {
                            AgentProtocol.Keys(request, "op");
                            Interlocked.Exchange(ref finishing, 1);
                            Wire.Write(pipe, Wire.Encode(new { ok = true }), Wire.MaxReply);
                            return;
                        }
                        var reply = new Map { { "ok", true } };
                        switch (name)
                        {
                            case "inspect":
                                AgentProtocol.Keys(request, "op", "offset");
                                reply.Add("page", surface.Inspect(AgentProtocol.Number(request["offset"], 0, 500000)));
                                break;
                            case "invoke":
                            case "set_text":
                                AgentProtocol.Keys(request, "op", "id", "value");
                                string id = AgentProtocol.Text(request["id"], 32), value = AgentProtocol.Text(request["value"], LiveCommon.MaxValue);
                                AgentProtocol.Check(LiveCommon.IsId(id) && (name == "set_text" || value == ""));
                                LiveCommon.CheckText(value);
                                surface.Act(id, name, value);
                                break;
                            case "open":
                                AgentProtocol.Keys(request, "op", "index");
                                surface.Open(AgentProtocol.Number(request["index"], 0, 7));
                                break;
                            case "scroll":
                                AgentProtocol.Keys(request, "op", "percent");
                                reply.Add("position", surface.Scroll(AgentProtocol.Number(request["percent"], 0, 100)));
                                break;
                            case "frame":
                                AgentProtocol.Keys(request, "op");
                                using (Bitmap frame = surface.Capture())
                                {
                                    reply["width"] = frame.Width;
                                    reply["height"] = frame.Height;
                                    reply["pixels"] = AgentProtocol.PackPixels(frame.Size, frame);
                                }
                                break;
                            default: throw new LiveFailure("unsupported");
                        }
                        Wire.Write(pipe, Wire.Encode(reply), Wire.MaxReply);
                    }
                    catch (Exception error) { Fail(pipe, error, "result"); }
                }
            }
            finally { Interlocked.Exchange(ref finishing, 1); }
        }
    }

    internal sealed class RemoteSurface : ILiveSurface
    {
        private readonly IDisposable channel;
        private readonly Func<Map, CancellationToken, Map> call;
        private readonly Func<bool> alive;
        private readonly bool web;
        private int disposed;
        public bool Valid { get { return Volatile.Read(ref disposed) == 0 && alive(); } }

        internal RemoteSurface(string[] pages, IPEndPoint proxy, CancellationToken cancel)
        {
            var start = new Map { { "op", "firefox" }, { "pages", pages } };
            if (proxy != null)
            {
                start["loopbackPort"] = proxy.Port;
                start["ipv6"] = proxy.Address.Equals(IPAddress.IPv6Loopback);
            }
            web = true;
            var agent = new AgentChannel(cancel);
            channel = agent;
            alive = () => agent.IsValid;
            call = agent.Call;
            try { Check(call(start, cancel)); }
            catch { Dispose(); throw; }
        }

        internal RemoteSurface(string app, CancellationToken cancel)
        {
            var local = new ApplicationChannel(app, cancel);
            channel = local;
            alive = () => local.Valid;
            call = local.Exchange;
            try { Check(call(null, cancel)); }
            catch { Dispose(); throw; }
        }

        private static Map Check(Map reply)
        {
            if (!Equals(Wire.Field(reply, "ok"), true)) throw new LiveFailure(Wire.Field(reply, "error") as string);
            return reply;
        }

        private Map Request(Map query) { return Check(call(query, CancellationToken.None)); }

        public Map Inspect(int offset)
        {
            var result = (Map)Request(new Map { { "op", "inspect" }, { "offset", offset } })["page"];
            AgentProtocol.Keys(result, "site", "title", "text", "nextOffset", "truncated", "controls");
            AgentProtocol.Text(result["site"], 255);
            AgentProtocol.Text(result["title"], 160);
            AgentProtocol.Text(result["text"], LiveCommon.MaxText);
            AgentProtocol.Flag(result["truncated"]);
            if (result["nextOffset"] != null) AgentProtocol.Number(result["nextOffset"], offset + 1, 500000);
            foreach (object c in AgentProtocol.Items(result["controls"], LiveCommon.MaxControls))
            {
                var item = c as Map;
                AgentProtocol.Keys(item, "control_id", "action", "role", "name", "value");
                AgentProtocol.Check(LiveCommon.IsId(item["control_id"] as string) &&
                    (Equals(item["action"], "invoke") || Equals(item["action"], "set_text")));
                AgentProtocol.Text(item["role"], 32);
                AgentProtocol.Text(item["name"], 120);
                AgentProtocol.Text(item["value"], 200);
            }
            return result;
        }

        public void Act(string id, string action, string value)
        {
            if (action != "invoke" && action != "set_text") throw new LiveFailure("unsupported");
            Request(new Map { { "op", action }, { "id", id }, { "value", value } });
        }
        public void Open(int index) { Request(new Map { { "op", "open" }, { "index", index } }); }
        public int Scroll(int percent)
        {
            return AgentProtocol.Number(Request(new Map { { "op", "scroll" }, { "percent", percent } })["position"], 0, 100);
        }
        public Bitmap Capture()
        {
            var result = Request(new Map { { "op", "frame" } });
            var size = new Size(AgentProtocol.Number(result["width"], 1, 4096), AgentProtocol.Number(result["height"], 1, 4096));
            if (web && size != new Size(1152, 800)) throw new LiveFailure("pixels");
            return AgentProtocol.UnpackPixels(size, result["pixels"]);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0) channel.Dispose();
        }
    }
}
