using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LightSpace
{
    // Compiled into the standalone, explicitly launched setup program only.
    internal static class AccountSetup
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct User1
        {
            internal string Name;
            internal IntPtr Password;
            internal int Age, Privilege;
            internal string Home, Comment;
            internal int Flags;
            internal string Script;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Attributes { internal int Length; internal IntPtr Descriptor; internal int Inherit; }

        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int NetUserAdd(string server, int level, ref User1 info, out int parameter);
        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int NetUserSetInfo(string server, string name, int level, ref int flags, out int parameter);
        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int NetUserDel(string server, string name);
        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int NetLocalGroupAddMembers(string server, string group, int level, ref IntPtr sid, int count);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool LogonUser(string user, string domain, IntPtr password, int type, int provider, out SafeFileHandle token);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateDirectory(string path, ref Attributes attributes);

        private static void RequireAdmin()
        {
            using (var user = WindowsIdentity.GetCurrent())
                if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator) || user.IsSystem)
                    throw new InvalidOperationException("需要本机使用者亲自确认管理员权限。");
        }

        internal static byte[] Generate()
        {
            string[] classes = { "ABCDEFGHJKLMNPQRSTUVWXYZ", "abcdefghijkmnopqrstuvwxyz", "23456789", "!#%+-_@?" };
            string all = String.Concat(classes);
            var buffer = new byte[AgentIdentity.SecretBytes];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(buffer);
            for (int i = 0; i < buffer.Length - 2; i += 2)
            {
                string chars = i / 2 < classes.Length ? classes[i / 2] : all;
                buffer[i] = (byte)chars[buffer[i] % chars.Length];
                buffer[i + 1] = 0;
            }
            buffer[buffer.Length - 2] = buffer[buffer.Length - 1] = 0;
            return buffer;
        }

        private static void Reserve()
        {
            string parent = Path.GetDirectoryName(AgentIdentity.Root);
            if (!Path.IsPathRooted(parent) || (File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0 ||
                new DriveInfo(Path.GetPathRoot(parent)).DriveFormat != "NTFS")
                throw new InvalidOperationException("账户记录需要本机 NTFS 数据目录。");
            var dacl = new RawSecurityDescriptor("O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;" +
                AgentIdentity.Operator.Value + ")");
            var bytes = new byte[dacl.BinaryLength];
            dacl.GetBinaryForm(bytes, 0);
            var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                var sa = new Attributes { Length = Marshal.SizeOf(typeof(Attributes)), Descriptor = pin.AddrOfPinnedObject() };
                // Atomic exclusive creation. Never write privileged data into a pre-existing directory.
                if (!CreateDirectory(AgentIdentity.Root, ref sa)) throw new Win32Exception();
            }
            finally { pin.Free(); }
        }

        private static void AddToUsers(SecurityIdentifier sid)
        {
            var bytes = new byte[sid.BinaryLength];
            sid.GetBinaryForm(bytes, 0);
            var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                IntPtr value = pin.AddrOfPinnedObject();
                int status = NetLocalGroupAddMembers(null, AgentIdentity.UsersGroup(), 0, ref value, 1);
                if (status != 1378) AgentIdentity.Check(status); // ERROR_MEMBER_IN_ALIAS
            }
            finally { pin.Free(); }
            if (!AgentIdentity.OnlyUsers()) throw new InvalidOperationException("无法确认该账户仅属于普通用户组。");
        }

        private static bool VerifyLogon(IntPtr password)
        {
            SafeFileHandle token;
            if (!LogonUser(AgentIdentity.Name, ".", password, 2, 0, out token)) throw new Win32Exception();
            using (token)
            using (var actual = new WindowsIdentity(token.DangerousGetHandle()))
            {
                var expected = AgentIdentity.Lookup();
                if (expected == null || expected.Sid != actual.User || actual.User == AgentIdentity.Operator ||
                    new WindowsPrincipal(actual).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new InvalidOperationException("未能确认独立标准账户的登录令牌。");
            }
            return true;
        }

        private static void WriteReceipt(SecurityIdentifier sid, string tag, byte[] secret)
        {
            byte[] box = ProtectedData.Protect(secret, AgentIdentity.Entropy(sid, tag), DataProtectionScope.CurrentUser);
            using (var stream = new FileStream(AgentIdentity.Receipt, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new BinaryWriter(stream, Encoding.UTF8))
            {
                writer.Write("LightSpace/1");
                writer.Write(AgentIdentity.Operator.Value);
                writer.Write(sid.Value);
                writer.Write(tag);
                writer.Write(box.Length);
                writer.Write(box);
                writer.Flush();
                stream.Flush(true);
            }
        }

        internal static void Create()
        {
            RequireAdmin();
            if (AgentIdentity.Lookup() != null || Directory.Exists(AgentIdentity.Root))
                throw new InvalidOperationException("同名账户或目录已经存在，未作更改。");
            string tag = Guid.NewGuid().ToString("N");
            int flags = AgentIdentity.Normal | 1; // UF_NORMAL_ACCOUNT | UF_SCRIPT
            bool added = false;
            SecurityIdentifier created = null;
            Reserve();
            try
            {
                AgentIdentity.CheckRoot();
                var clear = Generate();
                try
                {
                    var pin = GCHandle.Alloc(clear, GCHandleType.Pinned);
                    try
                    {
                        var info = new User1 { Name = AgentIdentity.Name, Password = pin.AddrOfPinnedObject(),
                            Comment = AgentIdentity.Prefix + tag, Flags = flags | AgentIdentity.Disabled, Privilege = 1 };
                        int parameter;
                        AgentIdentity.Check(NetUserAdd(null, 1, ref info, out parameter));
                        added = true;
                    }
                    finally { pin.Free(); }
                    var record = AgentIdentity.Lookup();
                    if (record == null || record.Comment != AgentIdentity.Prefix + tag || record.Sid == AgentIdentity.Operator)
                        throw new InvalidOperationException("创建后无法核对本次账户标识。");
                    created = record.Sid;
                    AddToUsers(created);
                    WriteReceipt(created, tag, clear);
                }
                finally { Array.Clear(clear, 0, clear.Length); }
                Match(created, tag);
                int unused;
                AgentIdentity.Check(NetUserSetInfo(null, AgentIdentity.Name, 1008, ref flags, out unused));
                AgentIdentity.Load().WithCredential(VerifyLogon);
            }
            catch
            {
                try
                {
                    if (added)
                    {
                        Match(created, tag);
                        AgentIdentity.Check(NetUserDel(null, AgentIdentity.Name));
                    }
                    RemoveFiles();
                }
                catch { throw new InvalidOperationException("设置未完成，回退未确认。请检查专用账户和记录，切勿删除其他账户。"); }
                throw;
            }
        }

        private static void Match(SecurityIdentifier sid, string tag)
        {
            var record = AgentIdentity.Lookup();
            if (sid == null || record == null || sid != record.Sid || record.Comment != AgentIdentity.Prefix + tag)
                throw new InvalidOperationException("账户标识与本次创建记录不符，拒绝更改。");
        }

        private static void RemoveFiles()
        {
            AgentIdentity.CheckRoot();
            File.Delete(AgentIdentity.Receipt);
            Directory.Delete(AgentIdentity.Root, false);
        }

        internal static void Remove(AgentIdentity expected)
        {
            RequireAdmin();
            using (var lease = AgentIdentity.OpenBinding(true))
            {
                // The user must still be able to remove an expired, verified
                // account. No logon and no group or policy change for removal.
                AgentIdentity bound = AgentIdentity.ReadBinding(lease, false);
                if (bound.Sid != expected.Sid || bound.Tag != expected.Tag)
                    throw new InvalidOperationException("账户已变化，已取消移除。");
                // Never enumerate/delete a profile, a workspace, or files under a user's home.
                Match(bound.Sid, bound.Tag);
                AgentIdentity.Check(NetUserDel(null, AgentIdentity.Name));
            }
            RemoveFiles();
        }
    }
}
