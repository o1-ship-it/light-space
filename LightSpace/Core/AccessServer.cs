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
        private readonly object gate = new object();
        private NamedPipeServerStream listener;
        private volatile bool stopping;
        private volatile bool available;
        internal bool Available { get { return available; } }

        internal AccessServer(Coordinator owner)
        {
            this.owner = owner;
            worker = new Thread(Run) { IsBackground = true, Name = "LightSpace access" };
            worker.Start();
        }

        private void Run()
        {
            while (!stopping)
            {
                var client = new Connection();
                try
                {
                    using (var stream = LocalPipe.Listen())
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
                            if ((client.Released && !terminal) || (client.Until == 0 && Interlocked.Increment(ref idle) >= 20))
                                stream.Dispose();
                        }, null, 500, 500))
                        {
                            while (!stopping && !client.Released)
                            {
                                var input = Wire.Decode(Wire.Read(stream, Wire.MaxRequest));
                                string name = Wire.Field(input, "name") as string;
                                var args = Wire.Field(input, "arguments") as Map;
                                bool ending = name == "stop_workspace" || name == "revoke_permission" && Equals(Wire.Field(args, "permission"), "all");
                                if (ending) Volatile.Write(ref finalReply, 1);
                                object result = owner.Invoke(client, name, args);
                                string encoded = Wire.Encode(new { close = client.Released, result });
                                if (!ending && !(result is ToolFailure) && !owner.CanDeliver(client))
                                {
                                    encoded = Wire.Encode(new { close = client.Released,
                                        result = Wire.Failure("expired", "连接或授权变化，已丢弃这次的响应。") });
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
                    owner.Disconnect(client);
                }
            }
        }

        public void Dispose()
        {
            stopping = true;
            lock (gate) { if (listener != null) listener.Dispose(); }
            worker.Join(2000);
        }
    }
}
