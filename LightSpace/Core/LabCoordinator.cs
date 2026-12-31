using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace LightSpace
{
    internal sealed partial class Coordinator
    {
        private CancellationTokenSource program, remoteReport;
        private bool runningProposal;
        private TaskCompletionSource<bool> projectCleanup;
#if LIGHTSPACE_CHECKS
        internal volatile LabTask TestRunner;
        internal Action<string> TestPythonBoundary;
#endif

        // Called under the same lock as approval, disconnect and expiration.
        private void ResetLabGrant()
        {
            if (space != null && space.Programs != null)
            {
                space.Programs.ResetGrant();
                if (space.PythonProject) space.Programs.Latest = null;
            }
            if (runningProposal && program != null) program.Cancel();
            if (remoteReport != null) remoteReport.Cancel();
        }

        private bool CurrentGrant()
        {
            var required = Rights.Execute | Rights.Read;
            return !paused && peer != null && peer.Approved && !peer.Released && now() < peer.Until &&
                (peer.Rights & required) == required;
        }

        internal void RejectProgram(Workspace expected, LabProgram proposal)
        {
            lock (gate)
            {
                if (expected == null || expected != space || expected.Programs == null || !CurrentGrant() || now() >= until)
                    throw new InvalidOperationException("任务或授权已失效。");
                expected.Programs.Decide(proposal, false);
                Record("本人拒绝了本次程序，未执行");
                version++;
            }
        }

        internal void CancelProgram(Workspace expected)
        {
            lock (gate)
            {
                if (expected != null && expected == space && program != null)
                {
                    program.Cancel();
                    Record("本人取消本次编译或运行");
                }
            }
        }

        internal bool RunningProgram(Workspace expected)
        {
            lock (gate) return expected != null && expected == space && program != null;
        }

        // The editor does not host the runtime or choose the interpreter.
        // A separate, disposable agent receives only the two reviewed strings.
        private LabResult RunSavedProject(Workspace expected, LabProgram item, int generation, CancellationToken token,
            PythonLaunch launch)
        {
            token.ThrowIfCancellationRequested();
            var one = new LabTask(new Options { Kind = SpaceKind.Lab, Engine = "python", UseAgent = true }, token);
            try
            {
#if LIGHTSPACE_CHECKS
                TestRunner=one;
#endif
                using (token.Register(one.Interrupt))
                {
                    lock (gate)
                    {
                        if (disposed || stopping || space != expected || !expected.Valid || generation != epoch ||
                            !CurrentGrant() || now() >= until) throw new OperationCanceledException();
                    }
                    return one.Run(item, true, token, launch);
                }
            }
            catch (Exception)
            {
                token.ThrowIfCancellationRequested();
                throw;
            }
            finally
            {
#if LIGHTSPACE_CHECKS
                TestRunner=null;
#endif
                try { one.Dispose(); }
                catch
                {
                    lock (gate)
                    {
                        cleanupFailed = true;
                        Record("本次程序清理未确认，已禁止再次运行");
                    }
                    throw new InvalidOperationException("本次执行器清理未确认。请结束任务并检查后台进程。");
                }
            }
        }

        // No MCP entry point can take this branch. The UI passes the exact
        // immutable object it displayed. Neither re-grants nor new submissions
        // can reuse the user's decision.
        internal LabResult RunProgram(Workspace expected, LabProgram item, bool assistant)
        {
            CancellationTokenSource stop;
            PythonLaunch launch = null;
            int generation;
            lock (gate)
            {
                if (item == null || expected == null || expected != space || expected.Programs == null || !expected.Valid ||
                    cleanupFailed || (expected.PythonProject && !assistant) ||
                    disposed || now() >= until || busy || expected.Engine == "documents")
                    throw new InvalidOperationException("请核对任务状态，等待上一次操作结束。");
                if (assistant)
                {
                    if (!CurrentGrant()) throw new InvalidOperationException("提交程序的授权已过期。");
                    expected.Programs.Decide(item, true);
                }
                else if (item == expected.Programs.Pending)
                    throw new InvalidOperationException("助手程序需要单独审阅。");
                generation = epoch;
                stop = program = new CancellationTokenSource();
                runningProposal = assistant;
                if (expected.PythonProject || expected.Engine == "python")
                {
                    var original = peer;
                    long sampled = Stopwatch.GetTimestamp();
                    long remaining = (assistant ? Math.Min(until, original.Until) : until) - now();
                    launch = new PythonLaunch(sampled, remaining, delegate
                    {
                        lock (gate)
                            return !disposed && !stopping && !cleanupFailed && space == expected && expected.Valid &&
                                program == stop && !stop.IsCancellationRequested && now() < until &&
                                (!assistant || original == peer && generation == epoch && CurrentGrant());
                    });
#if LIGHTSPACE_CHECKS
                    launch.TestBoundary = TestPythonBoundary;
#endif
                }
                if (expected.PythonProject) projectCleanup = new TaskCompletionSource<bool>();
                busy = true;
                version++;
                Record((assistant ? "本人批准助手程序 · " : "本机运行 · ") + LabSpec.Label(expected.PythonProject ? "python" : expected.Engine));
            }
            LabResult outgoing = null;
            try
            {
                var result = expected.PythonProject ? RunSavedProject(expected, item, generation, stop.Token, launch) :
                    expected.Lab.Run(item, assistant, stop.Token, launch);
#if LIGHTSPACE_CHECKS
                if (launch != null && launch.TestBoundary != null) launch.TestBoundary("returned");
#endif
                lock (gate)
                {
                    if (space != expected || now() >= until || !expected.Valid || stop.IsCancellationRequested ||
                        assistant && (epoch != generation || !CurrentGrant()))
                        throw new OperationCanceledException();
                    if (expected.PythonProject) expected.LastProject=new Workspace.ReviewedRun(item,result);
                    expected.Programs.Latest = outgoing = result;
                    Record("实验室 · " + result.Summary);
                    return result;
                }
            }
            catch (OperationCanceledException)
            {
                string message = launch == null ? "运行已取消，未交付本次结果。" : launch.Cancellation;
                Record(launch == null ? "本次程序已取消，结果未交付" : message);
                throw new InvalidOperationException(message);
            }
            finally
            {
                lock (gate)
                {
                    if (program == stop)
                    {
                        program = null;
                        runningProposal = false;
                        if (projectCleanup != null) { projectCleanup.TrySetResult(true); projectCleanup = null; }
                    }
                    if (space == expected)
                    {
                        if (assistant && epoch == generation) expected.Programs.Complete(item, outgoing);
                        Finish(expected);
                    }
                }
                stop.Dispose();
            }
        }
    }
}
