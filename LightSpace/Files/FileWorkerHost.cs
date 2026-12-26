#if !FILE_WORKER
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace LightSpace
{
    internal sealed class FileWorkerHost : IDisposable
    {
        private SafeFileHandle job, process;
        private AnonymousPipeServerStream commands, replies;
        private string executable;
        private int stopped;

        internal int ProcessId { get; private set; }
        internal bool SnapshotsOnly { get; private set; }
        internal bool IsRunning
        {
            get
            {
                if (Volatile.Read(ref stopped) != 0) return false;
                try { return WaitForSingleObject(process, 0) == 258 /* WAIT_TIMEOUT */; }
                catch (ObjectDisposedException) { return false; }
            }
        }

        internal FileWorkerHost(string desktop = null)
        {
            try
            {
                Guid id;
                if (desktop == null) id = Guid.NewGuid();
                else
                {
                    // The verified agent passes its own private desktop, never a
                    // request parameter. Its creation ACL includes this task SID.
                    var match = Regex.Match(desktop, @"\AService-0x[0-9a-f]+-[0-9a-f]+\$\\LightSpace_([0-9a-f]{32})\z",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                    if (!match.Success || !Guid.TryParseExact(match.Groups[1].Value, "N", out id) || id == Guid.Empty)
                        throw new FileRequestException(FileResult.Security);
                    SnapshotsOnly = true;
                }
                SecurityIdentifier sid = FileIsolation.TaskSid(id);
                CopyWorker(Guid.NewGuid(), sid);
                CreateJob();
                commands = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
                replies = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);

                // Owner-only synthetic file must be readable here and denied in the worker.
                string probePath = executable + ".private";
                using (var probe = new FileStream(probePath, FileMode.CreateNew, FileSystemRights.Read | FileSystemRights.Write,
                    FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.DeleteOnClose, PrivateFile(null)))
                using (var check = File.Open(probePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var token = FileIsolation.BootstrapToken(sid))
                using (var pinned = File.OpenRead(executable))
                {
                    Spawn(token, id, desktop);
                    commands.DisposeLocalCopyOfClientHandle();
                    replies.DisposeLocalCopyOfClientHandle();
                    Exchange(FileCommand.Hello, 0, null, null);
                }
            }
            catch { Dispose(); throw; }
        }

        private static FileSecurity PrivateFile(SecurityIdentifier executableSid)
        {
            var acl = new FileSecurity();
            acl.SetAccessRuleProtection(true, false);
            using (var user = WindowsIdentity.GetCurrent())
                acl.AddAccessRule(new FileSystemAccessRule(user.User, FileSystemRights.FullControl, AccessControlType.Allow));
            if (executableSid != null)
                acl.AddAccessRule(new FileSystemAccessRule(executableSid, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
            return acl;
        }

        private void CopyWorker(Guid id, SecurityIdentifier sid)
        {
            // Never grant access to the user's installation folder. Only this copy of
            // the compiled worker gets an additional per-task execute/read rule.
            string source = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "LightSpace.FileWorker.exe");
            if (!File.Exists(source)) throw new FileGrantException("缺少轻境文件执行器，请重新构建完整版本。");
            string path = Path.Combine(Path.GetTempPath(), "LightSpace-File-" + id.ToString("N") + ".exe");
            using (var input = File.OpenRead(source))
            using (var output = new FileStream(path, FileMode.CreateNew, FileSystemRights.Write,
                FileShare.None, 4096, FileOptions.None, PrivateFile(sid)))
            {
                executable = path;
                input.CopyTo(output);
            }
        }

        private void CreateJob()
        {
            job = CreateJobObject(IntPtr.Zero, null);
            FileIsolation.Require(!job.IsInvalid);
            var limits = new ExtendedLimits();
            // Kill on last handle close, no descendants, 192 MiB per process.
            limits.Basic.Flags = 0x2000 | 0x0008 | 0x0100;
            limits.Basic.ProcessLimit = 1;
            limits.ProcessMemory = new UIntPtr(192u * 1024 * 1024);
            FileIsolation.Require(SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(limits)));
            uint restrictUi = 0xff;
            FileIsolation.Require(SetInformationJobObject(job, 4, ref restrictUi, sizeof(uint)));
        }

        private void Spawn(SafeFileHandle token, Guid id, string desktop)
        {
            IntPtr size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref size);
            FileIsolation.Require(size != IntPtr.Zero);
            IntPtr list = Marshal.AllocHGlobal(size);
            var startup = new StartupEx();
            startup.Basic.Size = Marshal.SizeOf(startup);
            startup.Basic.Desktop = desktop ?? "";
            IntPtr handles = Marshal.AllocHGlobal(3 * IntPtr.Size);
            try
            {
                FileIsolation.Require(InitializeProcThreadAttributeList(list, 2, 0, ref size));
                startup.Attributes = list;
                Marshal.WriteIntPtr(handles, commands.ClientSafePipeHandle.DangerousGetHandle());
                Marshal.WriteIntPtr(handles, IntPtr.Size, replies.ClientSafePipeHandle.DangerousGetHandle());
                Marshal.WriteIntPtr(handles, 2 * IntPtr.Size, job.DangerousGetHandle());
                // HANDLE_LIST and JOB_LIST are applied atomically at process creation.
                FileIsolation.Require(UpdateProcThreadAttribute(list, 0, new IntPtr(0x20002), handles,
                    new IntPtr(2 * IntPtr.Size), IntPtr.Zero, IntPtr.Zero));
                FileIsolation.Require(UpdateProcThreadAttribute(list, 0, new IntPtr(0x2000D),
                    IntPtr.Add(handles, 2 * IntPtr.Size), new IntPtr(IntPtr.Size), IntPtr.Zero, IntPtr.Zero));
                string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                string env = "SystemRoot=" + windows + "\0WINDIR=" + windows + "\0\0";
                var command = new StringBuilder("\"" + executable + "\" " + id.ToString("N") + " " +
                    commands.GetClientHandleAsString() + " " + replies.GetClientHandleAsString());
                if (SnapshotsOnly) command.Append(" --snapshots");
                Child child;
                // CREATE_NO_WINDOW | EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT.
                FileIsolation.Require(CreateProcessAsUser(token, executable, command, IntPtr.Zero, IntPtr.Zero,
                    true, 0x08080400, env, windows, ref startup, out child));
                process = new SafeFileHandle(child.Process, true);
                ProcessId = checked((int)child.Pid);
                CloseHandle(child.Thread);
                bool assigned;
                FileIsolation.Require(IsProcessInJob(process, job, out assigned));
                if (!assigned) throw new FileGrantException("无法确认文件执行器受任务管理。");
            }
            finally
            {
                if (startup.Attributes != IntPtr.Zero) DeleteProcThreadAttributeList(list);
                Marshal.FreeHGlobal(handles);
                Marshal.FreeHGlobal(list);
                GC.KeepAlive(job);
            }
        }

        // Transfer only the selected object with the direction needed by this
        // operation. The worker never receives a host path or a directory token.
        private long GiveFile(SafeFileHandle file, bool write)
        {
            IntPtr target;
            const uint synchronize = 0x100000;
            uint rights = synchronize | (write ? 0x2u /* FILE_WRITE_DATA */ : 0x1u /* FILE_READ_DATA */);
            FileIsolation.Require(DuplicateHandle(GetCurrentProcess(), file, process, out target, rights, false, 0));
            return target.ToInt64();
        }

        internal byte[] Exchange(FileCommand cmd, int index, SafeFileHandle file, byte[] content)
        {
            if (SnapshotsOnly && (file != null || cmd == FileCommand.Import || cmd == FileCommand.Export))
                throw new FileRequestException(FileResult.Denied);
            if (!IsRunning) throw new InvalidOperationException("文件执行器已退出，请重新授权。");
            int done = 0;
            using (var timeout = new Timer(delegate
            {
                if (Interlocked.CompareExchange(ref done, 2, 0) == 0) Interrupt();
            }, null, 6000, Timeout.Infinite))
            {
                try
                {
                    using (var writer = new BinaryWriter(commands, Encoding.UTF8, true))
                    using (var reader = new BinaryReader(replies, Encoding.UTF8, true))
                    {
                        writer.Write((byte)cmd);
                        writer.Write(index);
                        if (file != null) writer.Write(GiveFile(file, cmd == FileCommand.Export));
                        if (content != null) FileWire.WriteBytes(writer, content);
                        writer.Flush();
                        var result = (FileResult)reader.ReadByte();
                        byte[] body = FileWire.ReadBytes(reader);
                        if (Interlocked.CompareExchange(ref done, 1, 0) != 0)
                            throw new TimeoutException("文件任务超时，已停止执行器。");
                        if (result != FileResult.Ok) throw new FileRequestException(result);
                        return body;
                    }
                }
                catch (FileRequestException) { throw; }
                catch (Exception error)
                {
                    Interrupt();
                    if (Volatile.Read(ref done) == 2) throw new TimeoutException("文件任务超时，已停止执行器。");
                    throw new InvalidOperationException("受限文件执行器已停止或通信中断。", error);
                }
                finally { Interlocked.CompareExchange(ref done, 1, 0); }
            }
        }

        internal void Interrupt()
        {
            if (Interlocked.Exchange(ref stopped, 1) == 0 && job != null && !job.IsInvalid)
            {
                try { TerminateJobObject(job, 1); }
                catch (ObjectDisposedException) { }
            }
        }

        public void Dispose()
        {
            Interrupt();
            bool stoppedCleanly = true;
            if (process != null)
            {
                stoppedCleanly = WaitForSingleObject(process, 2500) == 0;
                process.Dispose();
            }
            if (job != null) job.Dispose();
            if (commands != null) commands.Dispose();
            if (replies != null) replies.Dispose();
            if (executable != null)
            {
                for (int i = 0; i < 12; i++)
                {
                    try { File.Delete(executable); break; }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    Thread.Sleep(30);
                }
                if (File.Exists(executable)) throw new IOException("执行器已退出，临时程序清理未确认。");
            }
            if (!stoppedCleanly) throw new InvalidOperationException("未能确认文件执行器已退出。");
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Limits
        {
            internal long ProcessTime, JobTime;
            internal uint Flags;
            internal UIntPtr Min, Max;
            internal uint ProcessLimit;
            internal UIntPtr Affinity;
            internal uint Priority, Scheduling;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedLimits
        {
            internal Limits Basic;
            internal ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
            internal UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Startup
        {
            internal int Size;
            internal string Reserved, Desktop, Title;
            internal uint X, Y, Width, Height, Cols, Rows, Fill, Flags;
            internal short Show, ReservedBytes;
            internal IntPtr ReservedBuffer, Input, Output, Error;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct StartupEx { internal Startup Basic; internal IntPtr Attributes; }
        [StructLayout(LayoutKind.Sequential)]
        struct Child { internal IntPtr Process, Thread; internal uint Pid, Tid; }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcessAsUser(SafeFileHandle token, string exe, StringBuilder command,
            IntPtr processSecurity, IntPtr threadSecurity, bool inherit, uint flags, string environment,
            string directory, ref StartupEx startup, out Child child);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr bytes);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool UpdateProcThreadAttribute(IntPtr list, int flags, IntPtr key, IntPtr value, IntPtr size,
            IntPtr previous, IntPtr returned);
        [DllImport("kernel32.dll")] static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DuplicateHandle(IntPtr sourceProcess, SafeFileHandle sourceFile,
            SafeFileHandle targetProcess, out IntPtr targetFile, uint access, bool inherit, uint options);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateJobObject(IntPtr security, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref ExtendedLimits limits, int size);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref uint limits, int size);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool IsProcessInJob(SafeFileHandle process, SafeFileHandle job, out bool found);
        [DllImport("kernel32.dll")] static extern bool TerminateJobObject(SafeFileHandle job, uint code);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(SafeFileHandle handle, uint milliseconds);
    }
}
#endif
