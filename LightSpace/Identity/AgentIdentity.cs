using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace LightSpace
{
    // Fixed account and protected, data-only receipt. Nothing here accepts a caller's
    // account name, path, credential, command, or executable to run as administrator.
    internal sealed class AgentIdentity
    {
        internal const string Name = "LightSpaceAgent";
        internal const string Prefix = "LightSpace dedicated local worker / ";
        internal const int SecretBytes = 82; // 40 UTF-16 code units and a NUL
        internal const int Disabled = 2, Normal = 0x0200;
        internal static readonly SecurityIdentifier Admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        internal static readonly SecurityIdentifier Users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        internal static string Root { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "LightSpace.Identity.v1"); } }
        internal static string Receipt { get { return Path.Combine(Root, "binding.bin"); } }
        internal static SecurityIdentifier Operator { get { using (var user = WindowsIdentity.GetCurrent()) return user.User; } }
        internal readonly SecurityIdentifier Sid;
        internal readonly string Tag;
        private readonly byte[] sealedValue;

        private AgentIdentity(SecurityIdentifier sid, string tag, byte[] box)
        {
            Sid = sid;
            Tag = tag;
            sealedValue = box;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Info23
        {
            internal IntPtr Name, FullName, Comment;
            internal int Flags;
            internal IntPtr Sid;
        }

        internal sealed class Record
        {
            internal int Flags;
            internal string Comment;
            internal SecurityIdentifier Sid;
        }

        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int NetUserGetInfo(string server, string name, int level, out IntPtr data);
        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int NetUserGetLocalGroups(string server, string name, int level, int flags, out IntPtr data,
            int preferredLength, out int read, out int total);
        [DllImport("netapi32.dll")]
        private static extern int NetApiBufferFree(IntPtr data);

        internal static void Check(int status)
        {
            if (status != 0) throw new Win32Exception(status);
        }

        internal static Record Lookup()
        {
            IntPtr buffer;
            int status = NetUserGetInfo(null, Name, 23, out buffer);
            if (status == 2221) return null; // NERR_UserNotFound
            Check(status);
            try
            {
                var item = (Info23)Marshal.PtrToStructure(buffer, typeof(Info23));
                return new Record { Flags = item.Flags, Comment = Marshal.PtrToStringUni(item.Comment),
                    Sid = new SecurityIdentifier(item.Sid) };
            }
            finally { NetApiBufferFree(buffer); }
        }

        internal static string UsersGroup()
        {
            string full = Users.Translate(typeof(NTAccount)).Value;
            return full.Substring(full.LastIndexOf('\\') + 1);
        }

        // Intentionally conservative. Reject additional memberships, including indirect
        // administrative groups even if UAC has filtered the resulting access token.
        internal static bool OnlyUsers()
        {
            IntPtr data;
            int read, total;
            int status = NetUserGetLocalGroups(null, Name, 0, 1, out data, -1, out read, out total);
            try
            {
                Check(status);
                return read == 1 && total == 1 && String.Equals(UsersGroup(),
                    Marshal.PtrToStringUni(Marshal.ReadIntPtr(data)), StringComparison.OrdinalIgnoreCase);
            }
            finally { if (data != IntPtr.Zero) NetApiBufferFree(data); }
        }

        internal static bool IsReady
        {
            get { try { Load(); return true; } catch { return false; } }
        }

        internal static void CheckRoot()
        {
            if (!Path.IsPathRooted(Root) || (File.GetAttributes(Path.GetDirectoryName(Root)) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(Root) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("无法确认账户目录。");
            var acl = Directory.GetAccessControl(Root, AccessControlSections.Owner | AccessControlSections.Access);
            if (!acl.AreAccessRulesProtected || !Admins.Equals(acl.GetOwner(typeof(SecurityIdentifier))))
                throw new UnauthorizedAccessException("账户目录所有者或权限有变。");
            foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType != AccessControlType.Allow || Admins.Equals(rule.IdentityReference) ||
                    ((SecurityIdentifier)rule.IdentityReference).IsWellKnown(WellKnownSidType.LocalSystemSid)) continue;
                if (!Operator.Equals(rule.IdentityReference) ||
                    (rule.FileSystemRights & ~(FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize)) != 0)
                    throw new UnauthorizedAccessException("账户目录出现未授权的访问项。");
            }
        }

        // A shared read lease stays open in the station helper for the whole
        // task. Maintenance must obtain an exclusive lease before changing
        // the account. Neither lease exposes a password to a child process.
        internal static FileStream OpenBinding(bool exclusive = false)
        {
            if (!File.Exists(Receipt)) throw new InvalidOperationException("请先由本人运行「轻境账户.exe」完成专用账户设置。");
            CheckRoot();
            if ((File.GetAttributes(Receipt) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("账户记录不能是链接。");
            try { return new FileStream(Receipt, FileMode.Open, FileAccess.Read, exclusive ? FileShare.None : FileShare.Read); }
            catch (IOException ex)
            {
                throw new InvalidOperationException("专用账户正在使用或维护中，请先停止全部独立任务。", ex);
            }
        }

        internal static AgentIdentity Load()
        {
            using (var input = OpenBinding()) return ReadBinding(input, true);
        }

        internal static AgentIdentity ReadBinding(FileStream input, bool forLogon)
        {
            using (var r = new BinaryReader(input, Encoding.UTF8, true))
            {
                if (input.Length > 8192 || r.ReadString() != "LightSpace/1" || r.ReadString() != Operator.Value)
                    throw new InvalidOperationException("请使用最初配置此账户的 Windows 用户。");
                var sid = new SecurityIdentifier(r.ReadString());
                var tag = Guid.ParseExact(r.ReadString(), "N").ToString("N");
                int size = r.ReadInt32();
                if (size <= 0 || size != input.Length - input.Position) throw new InvalidDataException("账户记录不完整。");
                var item = Lookup();
                if (item == null || item.Sid != sid || sid == Operator || item.Comment != Prefix + tag ||
                    (item.Flags & Normal) == 0 || !OnlyUsers())
                    throw new InvalidOperationException("账户标识、说明或组成员有变，已拒绝使用。");
                if (forLogon && (item.Flags & (Disabled | 0x10 | 0x20 | 0x800000)) != 0)
                    throw new InvalidOperationException("专用账户已禁用、锁定或凭据已过期。请检查账户状态，未切换执行身份。");
                return new AgentIdentity(sid, tag, r.ReadBytes(size));
            }
        }

        internal static byte[] Entropy(SecurityIdentifier sid, string tag)
        {
            return Encoding.UTF8.GetBytes("LightSpace/1|" + Operator.Value + "|" + sid.Value + "|" + tag);
        }

        // Decrypt only around the native call. Never form a password string, put it in
        // arguments, environment, IPC or logs, or send the sealed value to a client.
        internal T WithCredential<T>(Func<IntPtr, T> callback)
        {
            byte[] clear = ProtectedData.Unprotect(sealedValue, Entropy(Sid, Tag), DataProtectionScope.CurrentUser);
            try
            {
                if (clear.Length != SecretBytes || clear[SecretBytes - 1] != 0 || clear[SecretBytes - 2] != 0)
                    throw new InvalidDataException("凭据记录无效。");
                var pin = GCHandle.Alloc(clear, GCHandleType.Pinned);
                try { return callback(pin.AddrOfPinnedObject()); }
                finally { pin.Free(); }
            }
            finally { Array.Clear(clear, 0, clear.Length); }
        }
    }
}
