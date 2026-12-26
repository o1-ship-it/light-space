using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal sealed class AgentChannel : IDisposable
    {
        private readonly object exchange = new object();
        private readonly NamedPipeServerStream pipe;
        private readonly PrivateStation station;
        private readonly AgentFolder folder;
        private readonly AgentProcess worker;
        private int disposed, interrupted;
        internal static string PipeName(Guid key) { return "LightSpace.Agent." + key.ToString("N"); }
        internal bool IsValid
        {
            get { return Volatile.Read(ref disposed) == 0 && Volatile.Read(ref interrupted) == 0 &&
                worker != null && worker.Alive && station.IsValid; }
        }

        internal AgentChannel(CancellationToken startup, bool files = false)
        {
            string step = "核对专用账户";
            try
            {
                startup.ThrowIfCancellationRequested();
                var account = AgentIdentity.Load();
                step = "创建专用目录和后台桌面";
                station = new PrivateStation(account.Sid, files);
                folder = station.Folder;
                var key = Guid.NewGuid();
                step = "准备专用通道";
                pipe = LocalPipe.Listen(PipeName(key), "D:P(A;;GA;;;" + AgentIdentity.Operator.Value +
                    ")(A;;0x100083;;;" + account.Sid.Value + ")");
                var wait = Task.Factory.FromAsync(pipe.BeginWaitForConnection, pipe.EndWaitForConnection, null);
                step = "启动独立账户进程";
                startup.ThrowIfCancellationRequested();
                worker = new AgentProcess(account, folder, station.DesktopPath, key);
                step = "等待独立进程";
                using (startup.Register(Interrupt))
                using (var timer = new Timer(delegate { Interrupt(); }, null, 15000, Timeout.Infinite))
                {
                    while (!wait.Wait(50))
                    {
                        startup.ThrowIfCancellationRequested();
                        if (!worker.Alive) throw new IOException();
                    }
                    uint actual;
                    if (!IsValid || !DesktopNative.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out actual) ||
                        actual != worker.Pid) throw new InvalidOperationException("后台任务进程与连接不符。");
                    step = "核对执行身份和访问权限";
                    Wire.Write(pipe, "LightSpace/3", 64);
                    if (Wire.Read(pipe, 256) != account.Sid.Value) throw new IOException();
                    folder.CheckOwner();
                    if (!IsValid) throw new IOException();
                }
                startup.ThrowIfCancellationRequested();
            }
            catch (Exception error)
            {
                string code = error is Win32Exception ? "，Windows " + ((Win32Exception)error).NativeErrorCode :
                    worker == null ? "" : "，执行器 " + worker.ExitDescription();
                Dispose();
                startup.ThrowIfCancellationRequested();
                if (error is InvalidOperationException && worker == null) throw;
                throw new InvalidOperationException(step + "失败" + code + "。已停止，未切换执行账户。", error);
            }
        }

        internal Map Call(Map request, CancellationToken cancel)
        {
            lock (exchange)
            {
                cancel.ThrowIfCancellationRequested();
                if (!IsValid) throw new InvalidOperationException("专用账户连接已失效。");
                try
                {
                    using (cancel.Register(Interrupt))
                    using (var timer = new Timer(delegate { Interrupt(); }, null, 30000, Timeout.Infinite))
                    {
                        Wire.Write(pipe, Wire.Encode(request), Wire.MaxReply);
                        var result = Wire.Decode(Wire.Read(pipe, Wire.MaxReply));
                        if (result == null || Volatile.Read(ref interrupted) != 0) throw new IOException();
                        return result;
                    }
                }
                catch (Exception ex)
                {
                    Interrupt();
                    cancel.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("独立账户通信中断。请检查任务状态。", ex);
                }
            }
        }

        private void Interrupt()
        {
            if (Interlocked.Exchange(ref interrupted, 1) != 0) return;
            if (worker != null) worker.Interrupt();
            if (pipe != null) pipe.Dispose();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            try
            {
                Interrupt();
                if (worker != null) worker.Dispose();
            }
            catch (Exception ex) { throw new InvalidOperationException("独立进程或临时目录清理未确认。", ex); }
            finally { if (station != null) station.Dispose(); }
        }
    }
}
