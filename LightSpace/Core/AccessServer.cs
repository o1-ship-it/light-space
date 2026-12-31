using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal sealed class AccessServer : IDisposable
    {
        private readonly Coordinator owner;
        private readonly Thread worker;
        private readonly AccessServer primary;
        private volatile AccessServer companion;
        internal Coordinator Other { get { var next = companion; return next == null ? null : next.owner; } }
        internal Coordinator EnablePair()
        {
            lock (gate)
            {
                if (stopping || primary != null) throw new InvalidOperationException();
                if (companion == null) companion = new AccessServer(new Coordinator(), this);
                return companion.owner;
            }
        }

        // Select a task on the first request only. A connected pipe never
        // follows the visible tab, a replacement task or a changed identity.
        private static string Mode(Snapshot state)
        {
            return state.Space!=null ? state.Space.Mode : state.Request==null ? null : state.Request.Mode;
        }

        private Coordinator Target(string mode, bool prepare)
        {
            var first = primary ?? this;
            var a = Mode(first.owner.State());
            var second = primary == null ? Other : owner;
            if (second == null && (a=="browser" || a=="application" ||
                prepare && (mode=="browser" || mode=="application")))
                second = first.EnablePair();
            if (second == null) return first.owner;
            var b = Mode(second.State());
            if (a==null && b==null) return first.owner;
            if (mode==null) return a!=null && b!=null ? null : a!=null ? first.owner : second;
            if (mode==a) return first.owner;
            if (mode==b) return second;
            if (prepare && (mode=="browser" && (a ?? b)=="application" ||
                mode=="application" && (a ?? b)=="browser"))
                return a==null ? first.owner : second;
            return a!=null ? first.owner : second;
        }

        private readonly object gate = new object();
        private NamedPipeServerStream listener;
        private volatile bool stopping;
        private volatile bool available;
        internal bool Available { get { return available; } }

        internal AccessServer(Coordinator owner, AccessServer parent = null)
        {
            this.owner = owner;
            primary = parent;
            worker = new Thread(Run) { IsBackground = true, Name = "LightSpace access" };
            worker.Start();
        }

        private void Run()
        {
            while (!stopping)
            {
                var client = new Connection();
                Coordinator target = null;
                try
                {
                    using (var stream = LocalPipe.Listen(primary != null))
                    {
                        lock (gate)
                        {
                            if (stopping) return;
                            listener = stream;
                            available = true;
                        }
                        stream.WaitForConnection();
                        LocalPipe.Verify(stream, true);
                        // Closing an idle or half-written connection releases the single local slot.
                        int idle = 0, finalReply = 0, grace = 0;
                        using (var watchdog = new Timer(delegate
                        {
                            // A stop releases rights before tearing down the job. Give only the
                            // metadata-only final reply time to confirm cleanup, never another read.
                            bool terminal = Volatile.Read(ref finalReply) != 0 && Interlocked.Increment(ref grace) <= 24;
                            // A polling connector may fetch one reason, never task data.
                            // Bound the idle slot even when the peer stops polling.
                            bool closingStatus = client.Released && client.EndReason != null &&
                                Volatile.Read(ref finalReply)==0 && Interlocked.Increment(ref grace)<=2;
                            if ((client.Released && !terminal && !closingStatus) || (client.Until == 0 && Interlocked.Increment(ref idle) >= 20))
                                stream.Dispose();
                        }, null, 500, 500))
                        {
                            while (!stopping && (!client.Released || client.EndReason != null))
                            {
                                var input = Wire.Decode(Wire.Read(stream, Wire.MaxRequest));
                                string name = Wire.Field(input, "name") as string;
                                var args = Wire.Field(input, "arguments") as Map;
                                bool ending = name == "stop_workspace" || name == "revoke_permission" && Equals(Wire.Field(args, "permission"), "all");
                                if (ending) Volatile.Write(ref finalReply, 1);
                                if (target == null) target = Target(Wire.Field(args, "mode") as string,
                                    name=="request_access" && Equals(Wire.Field(args,"prepare"),true));
                                if (target == null)
                                {
                                    Wire.Write(stream, Wire.Encode(new { close = true, result = Wire.Failure("mode_required",
                                        "浏览器和应用同时运行，请分别指定 browser 或 application 申请。") }), Wire.MaxReply);
                                    break;
                                }
                                object result = client.Released ? Wire.Failure("expired", "连接已结束。") :
                                    target.Invoke(client, name, args);
#if LIGHTSPACE_CHECKS
                                var boundary=target.TestBoundary;
                                if (boundary!=null) boundary("reply_"+name);
#endif
                                string encoded = Wire.Encode(new { close = client.Released, result });
                                if (!ending && !(result is ToolFailure) && !target.CanDeliver(client))
                                {
                                    // A local decision may have landed between Invoke and
                                    // delivery. Only refresh that connection's status.
                                    string fresh=name=="get_workspace_status" || name=="request_access"
                                        ? target.LatestStatusReply(client) : null;
                                    encoded = fresh ?? Wire.Encode(new { close = client.Released,
                                        result = Wire.Failure("expired", "连接或授权变化，已丢弃这次的响应。") });
                                }
                                if (client.Released && client.EndReason!=null)
                                {
                                    var last = name=="get_workspace_status" ?
                                        Wire.Success(new {state="disconnected", reason=client.EndReason}) :
                                        (object)Wire.Failure("expired", "连接已结束。");
                                    Wire.Write(stream,Wire.Encode(new {close=true,reason=client.EndReason,result=last}),Wire.MaxReply);
                                    break;
                                }
                                Wire.Write(stream, encoded, Wire.MaxReply);
                                Volatile.Write(ref finalReply, 0);
                            }
                        }
                    }
                }
                catch (Exception)
                {
                    if (stopping) return;
                    if (!available)
                    {
                        owner.Record("本机连接器不可用，请关闭其他轻境实例后重新打开");
                        return;
                    }
                }
                finally
                {
                    lock (gate) { listener = null; available = false; }
                    if (target != null) target.Disconnect(client);
                }
            }
        }

        public void Dispose()
        {
            stopping = true;
            lock (gate) { if (listener != null) listener.Dispose(); }
            if (companion != null)
            {
                companion.Dispose();
                companion.owner.Dispose();
            }
            worker.Join(2000);
        }
    }
}
