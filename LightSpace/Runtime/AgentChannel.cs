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

        private void CopyKit(string name, string destination, string expected)
        {
            string kit = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name);
            if (expected.Length != 64 || !File.Exists(kit))
                throw new InvalidOperationException("缺少实验运行包 " + name + "，请使用完整的轻境目录。");
            using (var src = File.OpenRead(kit))
            using (var hash = System.Security.Cryptography.SHA256.Create())
            {
                if (BitConverter.ToString(hash.ComputeHash(src)).Replace("-", "") != expected)
                    throw new InvalidOperationException("运行包与此版本不匹配，已拒绝启动。");
                src.Position = 0;
                using (var dst = new FileStream(Path.Combine(folder.Root, destination), FileMode.CreateNew, FileAccess.Write))
                    src.CopyTo(dst);
            }
        }

        // Optional, explicitly selected Google Chrome Headless Shell 159.0.8154.112 win64.
        // Pin the complete archive, retain notices and extract only to this task's read-only kit directory.
        internal void PrepareShell(CancellationToken cancel)
        {
            const string prefix = "chrome-headless-shell-win64/";
            const string expected = "7AD3B156FFC0C19E6CB6ECB2767C00B4D97496425D1792688E1A98BED58E8CCD";
            string to = Path.Combine(folder.Root, "chromium");
            var file = new FileInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "LightSpace.Chromium.zip"));
            if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint)!=0 || file.Length!=130120919)
                throw new InvalidOperationException("缺少匹配的 LightSpace.Chromium.zip，未切换浏览器或账户。");
            using (var input = file.OpenRead())
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                if (input.Length!=130120919 || BitConverter.ToString(sha.ComputeHash(input)).Replace("-","")!=expected)
                    throw new InvalidOperationException("Chromium 运行包校验失败，未启动浏览器。");
                input.Position = 0;
                using (var zip = new System.IO.Compression.ZipArchive(input, System.IO.Compression.ZipArchiveMode.Read))
                foreach (var item in zip.Entries)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (!item.FullName.StartsWith(prefix,StringComparison.Ordinal) || item.FullName.Contains("..") ||
                        item.FullName.IndexOfAny(new[]{':','\\'})>=0) throw new InvalidDataException();
                    if (item.Name.Length==0) continue;
                    string path = Path.GetFullPath(Path.Combine(to,item.FullName.Substring(prefix.Length)));
                    if (!path.StartsWith(to+"\\",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (var src=item.Open())
                    using (var dst=new FileStream(path,FileMode.CreateNew,FileAccess.Write)) src.CopyTo(dst);
                }
            }
        }

        internal void PrepareDocument() { CodeDocument.Install(folder.Root); }

        internal void PrepareWidgets(int major)
        {
            if (!IsValid) throw new LiveFailure("scope");
            WidgetRuntime.Stage(folder.Root,major);
        }

        internal void CopySample(string digest)
        {
            CopyKit(ApplicationChannel.Worker, ApplicationChannel.Worker, digest);
        }

        internal AgentChannel(CancellationToken startup, bool files = false, bool laboratory = false, bool native = false, bool frameworkMessages = false)
        {
            string step = "核对专用账户";
            try
            {
                startup.ThrowIfCancellationRequested();
                var account = AgentIdentity.Load();
                step = "创建专用目录和后台桌面";
                station = new PrivateStation(account.Sid, files, laboratory, frameworkMessages);
                folder = station.Folder;
                if (laboratory)
                {
                    step = "准备实验运行包";
                    CopyKit("LightSpace.Lab.zip", "kit.zip", LabKits.Runtime);
                    startup.ThrowIfCancellationRequested();
                    if (native) CopyKit("LightSpace.Native.zip", "native.zip", LabKits.Native);
                }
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

        internal int CopyCancelEvent(EventWaitHandle signal)
        {
            if (!IsValid) throw new InvalidOperationException("执行器连接无效。");
            return worker.CopyCancelEvent(signal.SafeWaitHandle);
        }

        internal Map Call(Map request, CancellationToken cancel)
        {
            return Call(request,cancel,null);
        }

        internal Map Call(Map request, CancellationToken cancel, Func<bool> confirm)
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
                        var result = LiveServer.Reply(pipe,confirm,Equals(Wire.Field(request,"op"),"overview"),
                            Equals(Wire.Field(request,"op"),"gesture"));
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

        internal void Interrupt()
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
