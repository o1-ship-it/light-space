using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace LightSpace
{
    // Disposable, per-task NTFS tree. The working account can execute only the
    // copied programs in this tree, not replace them. Only Work is writable.
    internal sealed class AgentFolder : IDisposable
    {
        private static readonly string[] Components =
            { "LightSpace.Agent.exe", "LightSpace.Desktop.exe", "LightSpace.FileWorker.exe" };
        internal const string Work = "work", Marker = "result.txt", Private = "private.bin", ReadOnly = "read.bin";
        internal readonly string Root;
        internal string Executable { get { return Path.Combine(Root, Components[0]); } }
        internal string Home { get { return Path.Combine(Root, Work); } }
        private readonly SecurityIdentifier target;
        private readonly byte[] marker;
        private int disposed;

        [StructLayout(LayoutKind.Sequential)]
        private struct Attributes { internal int Length; internal IntPtr Descriptor; internal int Inherit; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateDirectory(string path, ref Attributes security);

        private static void Reserve(string path, string descriptor)
        {
            var acl = new RawSecurityDescriptor(descriptor);
            byte[] raw = new byte[acl.BinaryLength];
            acl.GetBinaryForm(raw, 0);
            var pin = GCHandle.Alloc(raw, GCHandleType.Pinned);
            try
            {
                var attr = new Attributes { Length = Marshal.SizeOf(typeof(Attributes)), Descriptor = pin.AddrOfPinnedObject() };
                if (!CreateDirectory(path, ref attr)) throw new Win32Exception();
            }
            finally { pin.Free(); }
        }

        internal AgentFolder(SecurityIdentifier account, Guid id, Guid challenge, bool create, SecurityIdentifier lab = null)
        {
            if (account == null || account == AgentIdentity.Operator || id == Guid.Empty || challenge == Guid.Empty)
                throw new InvalidOperationException("任务目录标识无效。");
            target = account;
            marker = challenge.ToByteArray();
            string parent = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            Root = Path.Combine(parent, "LightSpace-Task-" + id.ToString("N"));
            using (new AuthorizedFolder(parent))
            {
                // Only the station child chooses the random name and creates it.
                // The manager will never accept a path supplied by the worker.
                if (!create)
                {
                    using (new AuthorizedFolder(Home))
                    {
                        var acl = Directory.GetAccessControl(Root, AccessControlSections.Owner | AccessControlSections.Access);
                        if (!acl.AreAccessRulesProtected || !AgentIdentity.Operator.Equals(acl.GetOwner(typeof(SecurityIdentifier))))
                            throw new UnauthorizedAccessException("任务目录的归属不符。");
                    }
                    return;
                }
                string owner = "D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;" + AgentIdentity.Operator.Value + ")";
                // GetLongPathNameW in LLVM needs to enumerate the task ancestors.
                // Only expose directory metadata to this task, never the files in them.
                string traverse = lab == null ? "" : "(A;;0x1200a9;;;" + lab.Value + ")";
                Reserve(Root, owner + traverse + "(A;OICI;0x1200a9;;;" + account.Value + ")");
                try
                {
                    // Allow creating content, but not replacing the work root.
                    Reserve(Home, owner + traverse + "(A;;0x1200af;;;" + account.Value + ")(A;OICIIO;0x1301bf;;;" + account.Value + ")");
                    foreach (var name in new[] { "Temp", "Local", "Roaming" })
                    {
                        string child = Path.Combine(Home, name);
                        if (lab != null && name == "Temp")
                            Reserve(child, owner + traverse + "(A;OICI;0x1301bf;;;" + account.Value + ")");
                        else Directory.CreateDirectory(child);
                    }
                    foreach (string name in Components)
                    {
                        string source = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name);
                        if (!File.Exists(source) || (File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
                            throw new InvalidOperationException("缺少独立任务组件，或组件是文件链接。请使用完整的轻境目录。");
                        using (var input = File.OpenRead(source))
                        using (var output = new FileStream(Path.Combine(Root, name), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            input.CopyTo(output);
                    }
                    // The negative control is always a generated fixture. No user file is probed.
                    Probe(Private, Guid.NewGuid().ToByteArray(), false);
                    Probe(ReadOnly, marker, true);
                }
                catch { Dispose(); throw; }
            }
        }

        private void Probe(string file, byte[] bytes, bool readable)
        {
            string path = Path.Combine(Root, file);
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                output.Write(bytes, 0, bytes.Length);
            var permission = new FileSecurity();
            permission.SetAccessRuleProtection(true, false);
            permission.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl, AccessControlType.Allow));
            if (target != AgentIdentity.Operator) permission.AddAccessRule(new FileSystemAccessRule(AgentIdentity.Operator,
                FileSystemRights.FullControl, AccessControlType.Allow));
            if (readable) permission.AddAccessRule(new FileSystemAccessRule(target, FileSystemRights.Read, AccessControlType.Allow));
            File.SetAccessControl(path, permission);
        }

        private static void ExpectDenied(string path, FileAccess access)
        {
            try { using (File.Open(path, FileMode.Open, access, FileShare.ReadWrite)) { } }
            catch (UnauthorizedAccessException) { return; }
            throw new InvalidOperationException("任务目录权限超出预期。");
        }

        // Runs in the child. FileMode.Open never creates a missing negative control.
        internal static void ExerciseAccess()
        {
            string root = AppDomain.CurrentDomain.BaseDirectory;
            ExpectDenied(Path.Combine(root, Private), FileAccess.Read);
            ExpectDenied(Path.Combine(root, ReadOnly), FileAccess.Write);
            var value = File.ReadAllBytes(Path.Combine(root, ReadOnly));
            if (value.Length != 16) throw new InvalidDataException();
            using (var writer = new FileStream(Path.Combine(root, Work, Marker), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                writer.Write(value, 0, value.Length);
        }

        // The kernel-assigned NTFS owner supplies independent evidence of the
        // identity doing the write. Never accept a self-reported SID by itself.
        internal void CheckOwner()
        {
            string path = Path.Combine(Home, Marker);
            using (var folder = new AuthorizedFolder(Home))
            {
                int size;
                using (var handle = folder.OpenInput(Marker, out size))
                using (var stream = new FileStream(handle, FileAccess.Read))
                using (var reader = new BinaryReader(stream))
                    if (size != marker.Length || !reader.ReadBytes(size).SequenceEqual(marker) ||
                        !target.Equals(stream.GetAccessControl().GetOwner(typeof(SecurityIdentifier))))
                        throw new InvalidOperationException("未能核对任务写入身份，已拒绝启动。");
            }
            File.Delete(path);
        }

        // Only the agent's own, generated work\Temp\job-<guid> children.
        // Never accept cleanup locations from a program, document or client.
        internal static void RemoveScratch(string path)
        {
            string root = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            string parent = Path.Combine(root, Work, "Temp");
            string name = Path.GetFileName(path);
            Guid id;
            if (!name.StartsWith("job-", StringComparison.Ordinal) ||
                !Guid.TryParseExact(name.Substring(4), "N", out id) ||
                !String.Equals(Path.Combine(parent, name), path, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(root).StartsWith("LightSpace-Task-", StringComparison.Ordinal))
                throw new IOException("Unexpected scratch directory");
            for (int i = 0; ; i++)
            {
                try { RemoveTree(path, 0); return; }
                catch (IOException) { if (i >= 10) throw; }
                catch (UnauthorizedAccessException) { if (i >= 10) throw; }
                Thread.Sleep(25);
            }
        }

        internal void ClearEndpoint()
        {
            using (var identity=WindowsIdentity.GetCurrent())
                if (identity.User!=target) throw new UnauthorizedAccessException();
            string endpoint=Path.Combine(Home,"code-profile","agent-host","local-endpoint");
            if (Directory.Exists(endpoint)) RemoveTree(endpoint,0);
        }

        private static void RemoveTree(string path, int depth)
        {
            if (depth > 48) throw new IOException("临时目录层级超出预期。");
            using (var folder = new AuthorizedFolder(path))
            {
                foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos())
                {
                    if ((item.Attributes & FileAttributes.ReparsePoint) != 0 ||
                        item.Name.EndsWith(".") || item.Name.EndsWith(" "))
                        throw new IOException("临时目录内出现链接或不明确的名称，已停止清理。");
                    if (item is DirectoryInfo) RemoveTree(item.FullName, depth + 1);
                    else if ((item.Attributes & FileAttributes.ReadOnly) != 0) folder.DeleteReadOnlyScratch(item.Name);
                    else File.Delete(item.FullName);
                }
            }
            Directory.Delete(path, false);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            for (int attempt = 0; ; attempt++)
            {
                try { RemoveTree(Root, 0); return; }
                catch (IOException) { if (attempt == 60) throw; }
                catch (UnauthorizedAccessException) { if (attempt == 60) throw; }
                Thread.Sleep(50);
            }
        }
    }
}
