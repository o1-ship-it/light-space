using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal sealed class LabProgram
    {
        internal readonly string Id = Guid.NewGuid().ToString("N");
        internal readonly string Code, Stdin;
        internal LabProgram(string code, string stdin)
        {
            LabSpec.ValidateProgram(code, stdin);
            Code = code;
            Stdin = stdin;
        }
    }

    internal sealed class LabResult
    {
        internal readonly string State, Phase, Output, Errors, Diagnostics;
        internal readonly int Exit, Milliseconds;
        internal readonly bool Assistant;

        internal LabResult(Map reply, bool assistant)
        {
            AgentProtocol.Keys(reply, "ok", "state", "phase", "exit", "milliseconds", "stdout", "stderr", "diagnostics");
            State = AgentProtocol.Text(reply["state"], 16);
            Phase = AgentProtocol.Text(reply["phase"], 8);
            Exit = AgentProtocol.Number(reply["exit"], Int32.MinValue, Int32.MaxValue);
            Milliseconds = AgentProtocol.Number(reply["milliseconds"], 0, 60000);
            Output = AgentProtocol.Text(reply["stdout"], 65536);
            Errors = AgentProtocol.Text(reply["stderr"], 32768);
            Diagnostics = AgentProtocol.Text(reply["diagnostics"], 98304);
            AgentProtocol.Check((Phase == "compile" || Phase == "run") &&
                new[] { "ok", "error", "timeout", "output_limit", "write_limit", "cancelled" }.Contains(State) &&
                (State != "ok" || Exit == 0 && Phase == "run"));
            Assistant = assistant;
        }

        internal string Summary
        {
            get
            {
                string outcome = State == "ok" ? "运行成功" : State == "error" ? (Phase == "compile" ? "编译失败" : "运行失败") :
                    LabSpec.Explanation(State);
                return outcome + "   ·   " + Milliseconds + " ms   ·   退出码 " + Exit;
            }
        }
        internal string Display
        {
            get
            {
                var text = new StringBuilder();
                if (Diagnostics.Length > 0) text.Append("编译信息\n").Append(Diagnostics.TrimEnd()).Append("\n\n");
                if (Output.Length > 0) text.Append(Output.TrimEnd('\n', '\r')).Append("\n");
                if (Errors.Length > 0) text.Append("\n标准错误\n").Append(Errors.TrimEnd());
                return text.Length == 0 ? "程序没有文本输出。" : text.ToString().TrimEnd();
            }
        }

        internal object ForClient(string id)
        {
            return Wire.Success(new { run_id = id, state = State, phase = Phase, exitCode = Exit, elapsedMs = Milliseconds,
                stdout = Output, stderr = Errors, diagnostics = Diagnostics });
        }
    }

    internal sealed class LabReport
    {
        internal readonly string Format, Title, Preview;
        internal readonly byte[] Bytes;
        internal readonly bool Assistant, Truncated;
        internal LabReport(string fmt, string title, Map output, bool assistant)
        {
            AgentProtocol.Keys(output, "ok", "data", "preview", "truncated");
            Format = fmt;
            Title = title;
            Assistant = assistant;
            Preview = AgentProtocol.Text(output["preview"], LabSpec.Material * 2);
            Truncated = AgentProtocol.Flag(output["truncated"]);
            Bytes = AgentProtocol.Bytes(output["data"], LabSpec.OutputBytes);
            AgentProtocol.Check(Bytes.Length >= 10 && Preview.Length != 0 &&
                (fmt == "pdf" ? Encoding.ASCII.GetString(Bytes, 0, 5) == "%PDF-" :
                    Bytes[0] == 0x50 && Bytes[1] == 0x4b && Bytes[2] == 3 && Bytes[3] == 4));
        }
        public override string ToString() { return (Assistant ? "助手" : "本机") + " · " + Format.ToUpperInvariant() + " · " + Title; }
    }

    internal sealed class LabTask : IDisposable
    {
        private readonly AgentChannel channel;
        private readonly EventWaitHandle interrupt;
        private readonly object exchange = new object();
        private int closed;
        private string remoteId, reviewState;
        private LabResult remoteResult;
        internal readonly string Language, Material, Format;
        internal readonly bool Truncated;
        internal volatile LabProgram Pending;
        internal volatile LabResult Latest;
        private readonly object reportsGate = new object();
        private volatile LabReport[] reports = new LabReport[0];
        internal LabReport[] Reports { get { return reports; } }
        internal bool Valid { get { return Volatile.Read(ref closed) == 0 && channel.IsValid; } }

        internal LabTask(Options options, CancellationToken startup)
        {
            if (options.Kind != SpaceKind.Lab || !options.UseAgent || options.Target != null || options.Program != null ||
                options.Pages == null || options.Pages.Length != 0 || options.FileDesktop != null || options.Folder != null ||
                options.SampleFiles || options.AllowOutputs || options.Snapshots != null || options.UseLocalProxy ||
                options.ApprovedRoute != null || options.ShareLocalProxy)
                throw new InvalidOperationException("实验室只允许独立账户和手动选取的材料。");
            Language = options.Engine;
            string reason = LabSpec.Missing(Language);
            if (reason != null) throw new InvalidOperationException(reason);
            Format = options.MaterialFormat ?? "";
            var bytes = options.MaterialBytes ?? new byte[0];
            if (bytes.Length > LabSpec.InputBytes || (bytes.Length == 0 ? Format.Length != 0 : !LabSpec.Materials.Contains(Format)))
                throw new InvalidOperationException("请选取一份不超过 5 MiB 的支持格式材料。");
            try
            {
                interrupt = new EventWaitHandle(false, EventResetMode.ManualReset);
                channel = new AgentChannel(startup, false, true, LabSpec.Native(Language));
                var info = Check(channel.Call(new Map { { "op", "lab" }, { "language", Language }, { "source", Format },
                    { "data", Convert.ToBase64String(bytes) }, { "signal", channel.CopyCancelEvent(interrupt) } }, startup));
                AgentProtocol.Keys(info, "ok", "preview", "truncated");
                Material = AgentProtocol.Text(info["preview"], LabSpec.Material * 2);
                Truncated = AgentProtocol.Flag(info["truncated"]);
            }
            catch { Dispose(); throw; }
        }

        private static Map Check(Map reply)
        {
            if (AgentProtocol.Flag(reply["ok"])) return reply;
            AgentProtocol.Keys(reply, "ok", "error");
            throw new InvalidOperationException(LabSpec.Explanation(AgentProtocol.Text(reply["error"], 32)));
        }

        // Cancellation is per invocation. The independent worker remains available
        // after a denied/aborted program. Stop closes the outer job unconditionally.
        private Map Call(Map request, CancellationToken cancel)
        {
            lock (exchange)
            {
                if (!Valid) throw new InvalidOperationException("实验任务已结束。");
                interrupt.Reset();
                using (cancel.Register(delegate { try { interrupt.Set(); } catch (ObjectDisposedException) { } }))
                {
                    cancel.ThrowIfCancellationRequested();
                    var reply = channel.Call(request, CancellationToken.None);
                    cancel.ThrowIfCancellationRequested();
                    return Check(reply);
                }
            }
        }

        internal LabResult Run(LabProgram proposal, bool assistant, CancellationToken token)
        {
            if (Language == "documents") throw new InvalidOperationException("此任务仅处理文档。");
            var reply = Call(new Map { { "op", "run" }, { "code", proposal.Code }, { "stdin", proposal.Stdin } }, token);
            return new LabResult(reply, assistant);
        }

        internal LabReport Prepare(string fmt, string title, string text, bool assistant, CancellationToken token)
        {
            LabSpec.ValidateReport(fmt, title, text);
            if (reports.Length >= 6) throw new InvalidOperationException("已有 6 份待保存报告，请本人先另存并移除。");
            var reply = Call(new Map { { "op", "report" }, { "format", fmt }, { "title", title }, { "text", text } }, token);
            return new LabReport(fmt, title, reply, assistant);
        }

        internal void Add(LabReport item)
        {
            lock (reportsGate)
            {
                if (!Valid || reports.Length >= 6) throw new InvalidOperationException("无法继续暂存报告。");
                reports = reports.Concat(new[] { item }).ToArray();
            }
        }

        internal void Remove(LabReport item)
        {
            lock (reportsGate) reports = reports.Where(x => x != item).ToArray();
        }

        internal object Read(int offset)
        {
            if (offset < 0 || offset > Material.Length || offset < Material.Length && Char.IsLowSurrogate(Material[offset]))
                return Wire.Failure("invalid_offset", "请使用上一段返回的 nextOffset。");
            int end = Math.Min(offset + 8000, Material.Length);
            if (end < Material.Length && Char.IsLowSurrogate(Material[end])) end--;
            return Wire.Success(new { format = Format, text = Material.Substring(offset, end - offset), truncated = Truncated,
                nextOffset = end == Material.Length ? (int?)null : end });
        }

        // The coordinator serializes admission and review with grant changes.
        // Only the current, still-authorized proposal ever receives a result.
        internal object Submit(Map args)
        {
            if (!Equals(args["language"], Language)) return Wire.Failure("language_mismatch", "请按已选语言提交。");
            if (Pending != null) return Wire.Failure("review_pending", "已有待审核程序，请等待本人处理。");
            var item = new LabProgram((string)args["code"], (string)args["stdin"]);
            remoteId = item.Id;
            remoteResult = null;
            reviewState = "awaiting_review";
            Pending = item;
            return Query(remoteId);
        }

        internal object Query(string id)
        {
            if (id != remoteId) return Wire.Failure("expired_run", "请求已失效，请核对当前授权。");
            return remoteResult == null ? Wire.Success(new { run_id = id, state = reviewState }) : remoteResult.ForClient(id);
        }

        internal void Decide(LabProgram item, bool allow)
        {
            if (item == null || item != Pending) throw new InvalidOperationException("申请已变更，请核对后重试。");
            Pending = null;
            reviewState = allow ? "running" : "rejected";
        }

        internal void Complete(LabProgram item, LabResult result)
        {
            if (remoteId == item.Id && reviewState == "running")
            {
                remoteResult = result;
                reviewState = result == null ? "failed" : result.State;
            }
        }

        internal void ResetGrant()
        {
            Pending = null;
            remoteId = null;
            reviewState = null;
            remoteResult = null;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref closed, 1) != 0) return;
            ResetGrant();
            Latest = null;
            lock (reportsGate) reports = new LabReport[0];
            try { if (channel != null) channel.Dispose(); }
            finally { if (interrupt != null) interrupt.Dispose(); }
        }
    }
}
