using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // Human-invoked, offline only. Identical content, actual stdio client, fresh
    // profile and job per round. Counterbalance all 3! launch orders.
    internal static class LiveSpeed
    {
        private sealed class Series
        {
            internal readonly List<double> Start = new List<double>(), Frames = new List<double>(),
                Workflow = new List<double>(), Stop = new List<double>(), Reads = new List<double>();
            private static string Distribution(List<double> series)
            {
                var t = series.OrderBy(v => v).ToArray();
                return String.Format(CultureInfo.InvariantCulture, "{0:0.0} [{1:0.0}..{2:0.0}] n={3}",
                    (t[(t.Length - 1) / 2] + t[t.Length / 2]) / 2, t.First(), t.Last(), t.Length);
            }
            public override string ToString()
            {
                return "startup=" + Distribution(Start) + " frame=" + Distribution(Frames) + " workflow=" + Distribution(Workflow) +
                    " first scan in workflow=" + Distribution(Reads) + " shutdown=" + Distribution(Stop);
            }
        }

        private static void Check(bool condition)
        {
            if (!condition) throw new InvalidOperationException("Cannot measure an unconfirmed operation");
        }

        private static string Find(Map reply, string label)
        {
            return (string)((object[])reply["controls"]).Cast<Map>().Single(item => Equals(item["name"], label))["control_id"];
        }

        private static void RunOne(Coordinator owner, string engine, Series stats, bool memory = false)
        {
            var watch = Stopwatch.StartNew();
            bool agent = engine == "firefox";
            owner.Start(new Options { Kind = SpaceKind.Browser, UseAgent = agent, Engine = engine });
            double init = watch.Elapsed.TotalMilliseconds;
            var task = owner.State().Space;
            Check(task.IsAgent == agent && task.Engine == engine);
            using (var client = new Client())
            {
                var ask = client.Tool("request_access", new { purpose = "离线速度验收", mode = "browser", one_frame = false,
                    permissions = new[] { "read","view","interact" }, duration_minutes = 2, require_agent = agent });
                owner.Authorize((string)ask["code"], Rights.Read | Rights.View | Rights.Interact, false);
                var status = client.Tool("get_workspace_status", new { });
                string workspace_id = (string)status["workspace_id"];
                Check(Equals(status["executionIdentity"], task.ExecutionIdentity));
                var read = new { workspace_id, offset = 0 };
                var view = new { workspace_id };
                var period = Stopwatch.StartNew();
                watch.Restart();
                var before = client.Tool("capture_workspace", view);
                stats.Frames.Add(watch.Elapsed.TotalMilliseconds);
                if (memory)
                {
                    UsageSample.Snapshot(Console.Out, task);
                    Thread.Sleep(8000);
                    Console.WriteLine("Idle after 8 seconds, same page and connection");
                    UsageSample.Snapshot(Console.Out, task);
                }
                foreach (string value in new[] { "成都", "青岛", "杭州" })
                {
                    watch.Restart();
                    var scan = client.Tool("inspect_controls", read);
                    double time = watch.Elapsed.TotalMilliseconds;
                    client.Tool("set_control_text", new { workspace_id, control_id = Find(scan, "城市或书名"), value });
                    var next = client.Tool("inspect_controls", read);
                    client.Tool("invoke_control", new { workspace_id, control_id = Find(next, "查找") });
                    var result = client.Tool("inspect_controls", read);
                    double workflow = watch.Elapsed.TotalMilliseconds;
                    Check(((string)result["text"]).Contains("「" + value + "」的结果 · 1 本"));
                    stats.Reads.Add(time);
                    stats.Workflow.Add(workflow);
                }
                int delay = 1080 - (int)period.ElapsedMilliseconds;
                if (delay > 0) Thread.Sleep(delay);
                watch.Restart();
                var after = client.Tool("capture_workspace", view);
                double capture = watch.Elapsed.TotalMilliseconds;
                Check(!((byte[])before["png"]).SequenceEqual((byte[])after["png"]) &&
                    ((byte[])after["png"]).SequenceEqual(task.LastFrame.Png));
                stats.Frames.Add(capture);
                client.Tool("revoke_permission", new { workspace_id, permission = "all" });
            }
            watch.Restart();
            owner.Stop("离线计时结束");
            var elapsed = watch.Elapsed.TotalMilliseconds;
            Check(owner.State().Space == null && !owner.State().CleanupFailed);
            stats.Stop.Add(elapsed);
            stats.Start.Add(init);
            Console.WriteLine("round {0} {1} startup={2:0} frame={3:0} workflow={4:0} end={5:0} ms",
                stats.Start.Count, engine, init, stats.Frames.Last(), stats.Workflow.Last(), elapsed);
        }

        internal static int Run(bool memory = false)
        {
            string[] engines = memory ? new[] { "firefox" } : new[] { "firefox", "chrome", "edge" };
            var table = engines.ToDictionary(k => k, k => new Series());
            using (var owner = new Coordinator())
            using (var server = new AccessServer(owner))
            {
                Check(SpinWait.SpinUntil(() => server.Available, 3000));
                foreach (var order in memory ? new[] { "0" } : new[] { "012", "120", "201", "210", "102", "021" })
                    foreach (var n in order)
                    {
                        string key = engines[n - '0'];
                        RunOne(owner, key, table[key], memory);
                    }
            }
            foreach (var p in table) Console.WriteLine("PASS ms median [min..max] " + p.Key + " " + p.Value);
            return 0;
        }
    }
}
