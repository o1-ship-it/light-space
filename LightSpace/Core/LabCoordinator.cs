using System;
using System.Threading;

namespace LightSpace
{
    internal sealed partial class Coordinator
    {
        private CancellationTokenSource program, remoteReport;
        private bool runningProposal;

        // Called under the same lock as approval, disconnect and expiration.
        private void ResetLabGrant()
        {
            if (space != null && space.Lab != null) space.Lab.ResetGrant();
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
                if (expected == null || expected != space || expected.Lab == null || !CurrentGrant() || now() >= until)
                    throw new InvalidOperationException("任务或授权已失效。");
                expected.Lab.Decide(proposal, false);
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

        // No MCP entry point can take this branch. The UI passes the exact
        // immutable object it displayed. Neither re-grants nor new submissions
        // can reuse the user's decision.
        internal LabResult RunProgram(Workspace expected, LabProgram item, bool assistant)
        {
            CancellationTokenSource stop;
            int generation;
            lock (gate)
            {
                if (item == null || expected == null || expected != space || expected.Lab == null || !expected.Valid ||
                    disposed || now() >= until || busy || expected.Engine == "documents")
                    throw new InvalidOperationException("请核对任务状态，等待上一次操作结束。");
                if (assistant)
                {
                    if (!CurrentGrant()) throw new InvalidOperationException("提交程序的授权已过期。");
                    expected.Lab.Decide(item, true);
                }
                else if (item == expected.Lab.Pending)
                    throw new InvalidOperationException("助手程序需要单独审阅。");
                generation = epoch;
                stop = program = new CancellationTokenSource();
                runningProposal = assistant;
                busy = true;
                version++;
                Record((assistant ? "本人批准助手程序 · " : "本机运行 · ") + LabSpec.Label(expected.Engine));
            }
            LabResult outgoing = null;
            try
            {
                var result = expected.Lab.Run(item, assistant, stop.Token);
                lock (gate)
                {
                    if (space != expected || now() >= until || !expected.Valid || stop.IsCancellationRequested ||
                        assistant && (epoch != generation || !CurrentGrant()))
                        throw new OperationCanceledException();
                    expected.Lab.Latest = outgoing = result;
                    Record("实验室 · " + result.Summary);
                    return result;
                }
            }
            catch (OperationCanceledException)
            {
                Record("本次程序已取消，结果未交付");
                throw new InvalidOperationException("运行已取消，未交付本次结果。");
            }
            finally
            {
                lock (gate)
                {
                    if (program == stop) { program = null; runningProposal = false; }
                    if (space == expected)
                    {
                        if (assistant && epoch == generation) expected.Lab.Complete(item, outgoing);
                        Finish(expected);
                    }
                }
                stop.Dispose();
            }
        }
    }
}
