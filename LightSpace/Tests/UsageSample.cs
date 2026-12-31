using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace LightSpace
{
    // Test-only. Use job membership and owned child IDs; never enumerate the user's processes.
    internal static class UsageSample
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool QueryInformationJobObject(IntPtr job, int kind, IntPtr data, int bytes, out int returned);

        private static T Get<T>(object o, string name)
        {
            return (T)o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(o);
        }

        private static int[] BrowserProcesses(BrowserTask browser)
        {
            var edge = Get<EdgeProcess>(Get<BrowserProtocol>(browser, "browser"), "edge");
            return JobProcesses(Get<IntPtr>(edge, "job"));
        }

        private static int[] LiveProcesses(Workspace task)
        {
            var live = Get<ILiveSurface>(task, "live");
            if (live is WebSurface)
            {
                var edge = Get<EdgeProcess>(Get<BrowserProtocol>(live, "chromium"), "edge");
                return JobProcesses(Get<IntPtr>(edge, "job"));
            }
            var channel = Get<IDisposable>(live, "channel");
            var agent = channel as AgentChannel;
            var job = agent == null ? Get<SafeFileHandle>(channel, "job") :
                Get<SafeFileHandle>(Get<AgentProcess>(agent, "worker"), "job");
            var ids = JobProcesses(job.DangerousGetHandle());
            GC.KeepAlive(job);
            if (agent == null) return ids;
            var builder = Get<Process>(Get<PrivateStation>(agent, "station"), "builder");
            return ids.Concat(new[] { builder.Id }).ToArray();
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

        // Foreground changes outside the fixture are normal. Compare ownership
        // with our job only, without collecting other windows, titles or input.
        internal sealed class ForegroundCheck : IDisposable
        {
            private readonly ManualResetEventSlim stop = new ManualResetEventSlim();
            private readonly Task poll;
            private int samples;
            private readonly string name;
            internal ForegroundCheck(Workspace task) : this(task.Engine,()=>LiveProcesses(task)) {}

            // Start after the private worker joins the Job but before the
            // application is launched. Keep sampling through Job termination.
            internal ForegroundCheck(SafeFileHandle job)
                : this("independent job (launch through cleanup)",()=>JobProcesses(job.DangerousGetHandle(),true)) {}

            private ForegroundCheck(string label,Func<int[]> members)
            {
                name = label;
                poll = Task.Factory.StartNew(delegate {
                    do
                    {
                        var ours = members();
                        uint pid;
                        if (DesktopNative.GetWindowThreadProcessId(GetForegroundWindow(), out pid) != 0)
                        {
                            if (Array.IndexOf(ours, (int)pid) >= 0)
                                throw new InvalidOperationException("Background process took foreground: " + name);
                            samples++;
                        }
                    } while (!stop.Wait(15));
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }

            public void Dispose()
            {
                stop.Set();
                try { poll.GetAwaiter().GetResult(); }
                finally { stop.Dispose(); }
                if (samples == 0) throw new InvalidOperationException("No foreground observations for " + name);
                Console.WriteLine("PASS {0}: no task-owned foreground window during {1} samples", name, samples);
            }
        }

        private static int[] JobProcesses(IntPtr job,bool allowEmpty=false)
        {
            const int bytes = 8 + 256 * 8;
            IntPtr data = Marshal.AllocHGlobal(bytes);
            try
            {
                int used;
                if (!QueryInformationJobObject(job, 3, data, bytes, out used)) throw new Exception("Job statistics unavailable");
                int count = Marshal.ReadInt32(data, 4);
                if (count < (allowEmpty ? 0 : 1) || count > 256) throw new Exception("Unexpected job size");
                int[] ids = new int[count];
                for (int i = 0; i < count; i++) ids[i] = Marshal.ReadIntPtr(data, 8 + i * IntPtr.Size).ToInt32();
                return ids;
            }
            finally { Marshal.FreeHGlobal(data); }
        }

        internal static void Snapshot(TextWriter log, Workspace task)
        {
            string mode = task == null ? "idle" : (task.IsAgent ? "agent-" : "") + task.Mode;
            using (var host = Process.GetCurrentProcess())
                log.WriteLine("MEM {0}: manager WS {1:F1} MiB, private {2:F1} MiB, handles {3}",
                    mode, host.WorkingSet64 / 1048576d, host.PrivateMemorySize64 / 1048576d, host.HandleCount);
            if (task == null) return;
            int[] ids;
            if (task.IsLive) ids = LiveProcesses(task);
            else if (task.IsAgent)
            {
                var channel = Get<AgentChannel>(Get<AgentTask>(task, "agent"), "channel");
                var job = Get<SafeFileHandle>(Get<AgentProcess>(channel, "worker"), "job");
                var station = Get<Process>(Get<PrivateStation>(channel, "station"), "builder");
                ids = JobProcesses(job.DangerousGetHandle()).Concat(new[] { station.Id }).ToArray();
                GC.KeepAlive(job);
            }
            else if (task.Kind == SpaceKind.Note)
            {
                var desktop = Get<DesktopTask>(task, "note");
                ids = new[] { (int)desktop.NoteProcessId, (int)desktop.FrameProcessId };
            }
            else if (task.Kind == SpaceKind.Files)
                ids = new[] { Get<FileWorkerHost>(Get<FileTask>(task, "files"), "host").ProcessId };
            else if (task.Kind == SpaceKind.Reader) ids = BrowserProcesses(Get<BrowserTask>(task, "reader"));
            else return;
            long working = 0, allocated = 0;
            int count = 0;
            foreach (int id in ids)
            {
                try
                {
                    using (var child = Process.GetProcessById(id))
                    {
                        long ws = child.WorkingSet64, priv = child.PrivateMemorySize64;
                        working += ws;
                        allocated += priv;
                        count++;
                    }
                }
                catch (ArgumentException) { /* a short-lived child exited */ }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { /* metrics withheld across accounts */ }
            }
            log.WriteLine("MEM {0}: {1}/{2} worker processes, sum WS {3:F1} MiB, private {4:F1} MiB",
                mode, count, ids.Length, working / 1048576d, allocated / 1048576d);
        }

        internal static async Task Idle(TextWriter log)
        {
            using (var self = Process.GetCurrentProcess())
            {
                TimeSpan before = self.TotalProcessorTime;
                var watch = Stopwatch.StartNew();
                await Task.Delay(3000);
                self.Refresh();
                log.WriteLine("CPU idle: {0:F0} ms CPU for {1} ms wall time", (self.TotalProcessorTime - before).TotalMilliseconds, watch.ElapsedMilliseconds);
            }
        }
    }
}
