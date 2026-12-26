#if !FILE_WORKER
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace LightSpace
{
    internal sealed class FileTask : IDisposable
    {
        private readonly object gate = new object();
        private readonly bool allowOutputs;
        private readonly List<string> inputs = new List<string>(), outputs = new List<string>();
        private readonly FileWorkerHost host;
        private int revoked;
        private bool disposed;

        internal bool IsValid { get { return Volatile.Read(ref revoked) == 0 && host.IsRunning; } }

        internal string SecuritySummary
        {
            get
            {
                if (!IsValid) return "文件授权已停止";
                return allowOutputs ? "受限令牌 · 只读快照 · 输出待另存" : "受限令牌 · 只读快照";
            }
        }

        private FileTask(bool allowOutputs, string desktop)
        {
            this.allowOutputs = allowOutputs;
            host = new FileWorkerHost(desktop);
        }

        internal static FileTask Create(string inputFolder, bool allowOutputs,
            IEnumerable<KeyValuePair<string, byte[]>> snapshots = null, string desktop = null)
        {
            if (inputFolder != null && snapshots != null)
                throw new FileGrantException("文件任务只能选择一种输入来源。");
            if (desktop != null && snapshots == null)
                throw new FileRequestException(FileResult.Denied);
            FileTask task = null;
            try
            {
                task = new FileTask(allowOutputs, desktop);
                if (inputFolder != null) task.Import(inputFolder);
                if (snapshots != null)
                    foreach (var item in snapshots)
                    {
                        AuthorizedFolder.ValidateName(item.Key);
                        if (item.Value == null || item.Value.Length > FileWire.MaxBytes || task.inputs.Count == FileWire.MaxFiles)
                            throw new FileRequestException(FileResult.Size);
                        if (Find(task.inputs, item.Key) >= 0) throw new FileGrantException("文件名仅大小写不同，请先区分名称。");
                        task.host.Exchange(FileCommand.ImportSnapshot, task.inputs.Count, null, item.Value);
                        task.inputs.Add(item.Key);
                    }
                task.host.Exchange(FileCommand.Seal, allowOutputs ? 1 : 0, null, null);
                return task;
            }
            catch (Exception error)
            {
                if (task != null) task.Dispose();
                if (error is FileGrantException || error is FileRequestException) throw;
                throw new FileGrantException("无法建立受限文件任务，请检查执行器、文件夹和普通用户权限。");
            }
        }

        private void Import(string inputFolder)
        {
            using (var folder = new AuthorizedFolder(inputFolder))
            {
                foreach (string name in folder.InputNames())
                {
                    if (inputs.Count == FileWire.MaxFiles) throw new FileRequestException(FileResult.Size);
                    if (Find(inputs, name) >= 0) throw new FileGrantException("文件名仅大小写不同，请先区分名称。");
                    int size;
                    using (var input = folder.OpenInput(name, out size))
                        host.Exchange(FileCommand.Import, size, input, null);
                    inputs.Add(name);
                }
            }
        }

        private void CheckActive()
        {
            if (!IsValid) throw new FileGrantException("文件任务已停止，请重新授权。");
        }

        private static int Find(List<string> names, string name)
        {
            return names.FindIndex(n => String.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        }

        private static int Index(List<string> names, string name)
        {
            int index = Find(names, name);
            if (index < 0) throw new FileGrantException("文件不在本次任务的授权范围内。");
            return index;
        }

        internal string[] ListInputs()
        {
            lock (gate) { CheckActive(); return inputs.ToArray(); }
        }

        internal string[] ListOutputs()
        {
            lock (gate) { CheckActive(); return outputs.ToArray(); }
        }

        internal string ReadInput(string name) { return Read(inputs, FileCommand.ReadInput, name); }
        internal string ReadOutput(string name) { return Read(outputs, FileCommand.ReadOutput, name); }

        private string Read(List<string> names, FileCommand command, string name)
        {
            lock (gate)
            {
                CheckActive();
                byte[] bytes = host.Exchange(command, Index(names, name), null, null);
                int offset = command == FileCommand.ReadInput && bytes.Length >= 3 &&
                    bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf ? 3 : 0;
                string text = FileWire.Utf8.GetString(bytes, offset, bytes.Length - offset);
                CheckActive();
                return text;
            }
        }

        internal void WriteOutput(string name, string text)
        {
            lock (gate)
            {
                CheckActive();
                if (!allowOutputs) throw new FileRequestException(FileResult.Denied);
                if (text == null) throw new FileRequestException(FileResult.Text);
                try
                {
                    AuthorizedFolder.ValidateName(name);
                    if (Find(outputs, name) >= 0) throw new FileGrantException("已有同名结果，请使用新的文件名。");
                    if (text.Length > FileWire.MaxBytes || FileWire.Utf8.GetByteCount(text) > FileWire.MaxBytes)
                        throw new FileRequestException(FileResult.Size);
                    host.Exchange(FileCommand.WriteOutput, 0, null, FileWire.Utf8.GetBytes(text));
                }
                catch (EncoderFallbackException) { throw new FileRequestException(FileResult.Text); }
                CheckActive();
                outputs.Add(name);
            }
        }

        // Called only by the trusted UI, after the person picks a fresh destination.
        internal void ExportOutput(string name, string destinationPath)
        {
            lock (gate)
            {
                CheckActive();
                if (host.SnapshotsOnly) throw new FileRequestException(FileResult.Denied);
                int index = Index(outputs, name);
                try
                {
                    using (var folder = new AuthorizedFolder(Path.GetDirectoryName(destinationPath)))
                    {
                        folder.ExportNew(Path.GetFileName(destinationPath), delegate(Microsoft.Win32.SafeHandles.SafeFileHandle file)
                        {
                            CheckActive();
                            host.Exchange(FileCommand.Export, index, file, null);
                            CheckActive();
                        });
                    }
                }
                catch (FileGrantException) { throw; }
                catch (Exception) { throw new FileGrantException("未能另存结果，请检查文件授权和目标位置。"); }
            }
        }

        public void Dispose()
        {
            // Revoke first. Terminating the job unblocks an in-flight pipe read; do
            // not wait for that reader to release the gate before interrupting it.
            Interlocked.Exchange(ref revoked, 1);
            host.Interrupt();
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                inputs.Clear();
                outputs.Clear();
                host.Dispose();
            }
        }
    }
}
#endif
