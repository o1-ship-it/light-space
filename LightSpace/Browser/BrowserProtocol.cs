using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace LightSpace
{
    // This is a private, sequential DevTools channel. The agent never supplies method names or JavaScript.
    internal sealed class BrowserProtocol : IDisposable
    {
        private readonly EdgeProcess edge;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 14 * 1024 * 1024, RecursionLimit = 64 };
        private readonly byte[] buffer = new byte[16384];
        private int cursor, available, requestId;
        private string session;
        private volatile bool broken;
        internal bool IsValid { get { return !broken && edge.IsValid; } }

        internal bool Owns(int pid) { return edge.Owns(pid); }

        internal BrowserProtocol(CancellationToken startup = default(CancellationToken), bool chrome = false, int relay = 0)
        {
            startup.ThrowIfCancellationRequested();
            edge = new EdgeProcess(chrome, relay);
            try
            {
                var targets = (System.Collections.IEnumerable)Call("Target.getTargets", new { }, startup)["targetInfos"];
                string page = null;
                foreach (Dictionary<string, object> target in targets)
                {
                    if (Equals(target["type"], "page") && Equals(target["url"], "about:blank"))
                        page = (string)target["targetId"];
                }
                if (page == null) page = (string)Call("Target.createTarget", new { url = "about:blank" }, startup)["targetId"];
                session = (string)Call("Target.attachToTarget", new { targetId = page, flatten = true }, startup)["sessionId"];
                Call("Network.enable", new { }, startup);
                if (relay == 0)
                {
                    Call("Network.setBlockedURLs", new { urls = new[] { "*" } }, startup);
                    Call("Network.emulateNetworkConditions", new { offline = true, latency = 0, downloadThroughput = -1, uploadThroughput = -1 }, startup);
                }
                else
                {
                    Call("Network.setBlockedURLs", new { urls = new[] { "file:*", "ftp:*", "http:*", "ws:*", "chrome:*", "edge:*" } }, startup);
                    Call("Browser.setDownloadBehavior", new { behavior = "deny" }, startup);
                    Call("Browser.setPermission", new { permission = new { name = "geolocation" }, setting = "denied" }, startup);
                }
                Call("Emulation.setDeviceMetricsOverride", new { width = 1152, height = 800, deviceScaleFactor = 1, mobile = false }, startup);
                Call("Page.enable", new { }, startup);
            }
            catch { edge.Dispose(); throw; }
        }

        internal Dictionary<string, object> Call(string method, object parameters, CancellationToken cancellation = default(CancellationToken))
        {
            cancellation.ThrowIfCancellationRequested();
            if (broken) throw new InvalidOperationException("浏览器已断开，请结束任务后重试。");
            var command = new Dictionary<string, object> { { "id", ++requestId }, { "method", method }, { "params", parameters } };
            if (session != null) command["sessionId"] = session;
            byte[] packet = Encoding.UTF8.GetBytes(json.Serialize(command) + "\0");
            var io = Task.Run(delegate
            {
                edge.Commands.Write(packet, 0, packet.Length);
                edge.Commands.Flush();
                for (;;)
                {
                    string message = ReadPacket();
                    var reply = json.Deserialize<Dictionary<string, object>>(message);
                    object id;
                    if (!reply.TryGetValue("id", out id) || !Equals(id, requestId)) continue;
                    if (reply.ContainsKey("error")) throw new InvalidOperationException("浏览器拒绝执行 " + method + "。");
                    return (Dictionary<string, object>)reply["result"];
                }
            });
            try
            {
                if (!io.Wait(10000, cancellation))
                {
                    broken = true;
                    edge.Dispose();
                    throw new TimeoutException("本次浏览器未响应，已结束本次浏览。");
                }
                return io.Result;
            }
            catch (AggregateException ex)
            {
                broken = true;
                throw new InvalidOperationException("无法读取浏览器响应，已取消本次操作。", ex.GetBaseException());
            }
        }

        private string ReadPacket()
        {
            using (var message = new MemoryStream())
            {
                for (;;)
                {
                    if (cursor == available)
                    {
                        cursor = 0;
                        available = edge.Replies.Read(buffer, 0, buffer.Length);
                        if (available <= 0) throw new EndOfStreamException();
                    }
                    int end = Array.IndexOf(buffer, (byte)0, cursor, available - cursor);
                    int count = (end < 0 ? available : end) - cursor;
                    if (message.Length + count > json.MaxJsonLength) throw new IOException("DevTools response too large");
                    message.Write(buffer, cursor, count);
                    cursor += count;
                    if (end >= 0)
                    {
                        cursor++;
                        return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                    }
                }
            }
        }

        internal string Evaluate(string expression, CancellationToken cancellation = default(CancellationToken))
        {
            var reply = Call("Runtime.evaluate", new { expression, returnByValue = true, awaitPromise = true }, cancellation);
            var result = (Dictionary<string, object>)reply["result"];
            if (reply.ContainsKey("exceptionDetails") || !result.ContainsKey("value"))
                throw new InvalidOperationException("无法生成阅读视图。");
            return Convert.ToString(result["value"]);
        }

        public void Dispose() { edge.Dispose(); }
    }
}
