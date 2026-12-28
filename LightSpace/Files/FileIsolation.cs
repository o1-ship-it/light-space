using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace LightSpace
{
    internal static class FileIsolation
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SidAndAttributes { internal IntPtr Sid; internal uint Attributes; }

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool CreateRestrictedToken(IntPtr source, uint options, int disabledCount, IntPtr disabled,
            int removedCount, IntPtr removed, int count, [In] SidAndAttributes[] restrict, out SafeFileHandle result);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool SetTokenInformation(SafeFileHandle token, int kind, ref IntPtr info, int length);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool DuplicateToken(SafeFileHandle source, int level, out SafeFileHandle result);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool SetThreadToken(IntPtr thread, SafeFileHandle token);
        [DllImport("advapi32.dll")] static extern bool IsTokenRestricted(IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool GetTokenInformation(IntPtr token, int kind, IntPtr info, int length, out int returned);

        internal static void Require(bool ok)
        {
            if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        // This SID is only a restriction in a token, never a Windows account.
        internal static SecurityIdentifier TaskSid(Guid id)
        {
            byte[] bytes = id.ToByteArray();
            return new SecurityIdentifier(String.Format(System.Globalization.CultureInfo.InvariantCulture,
                "S-1-5-21-{0}-{1}-{2}-{3}", BitConverter.ToUInt32(bytes, 0), BitConverter.ToUInt32(bytes, 4),
                BitConverter.ToUInt32(bytes, 8), BitConverter.ToUInt32(bytes, 12)));
        }

        private static SafeFileHandle Restrict(WindowsIdentity user, params SecurityIdentifier[] restrictions)
        {
            var list = new SidAndAttributes[restrictions.Length];
            try
            {
                for (int i = 0; i < list.Length; i++)
                {
                    var bytes = new byte[restrictions[i].BinaryLength];
                    restrictions[i].GetBinaryForm(bytes, 0);
                    list[i].Sid = Marshal.AllocHGlobal(bytes.Length);
                    Marshal.Copy(bytes, 0, list[i].Sid, bytes.Length);
                }
                SafeFileHandle result;
                const int disableMaxPrivilege = 1;
                Require(CreateRestrictedToken(user.Token, disableMaxPrivilege, 0, IntPtr.Zero, 0, IntPtr.Zero,
                    list.Length, list, out result));
                return result;
            }
            finally
            {
                foreach (SidAndAttributes item in list)
                    if (item.Sid != IntPtr.Zero) Marshal.FreeHGlobal(item.Sid);
            }
        }

#if FILE_WORKER
        // The CLR needs to load public OS libraries at startup. Once initialized, the
        // only thread processing file requests gets a second pass limited to this task.
        internal static void NarrowCurrentThread(SecurityIdentifier taskSid)
        {
            using (var identity = WindowsIdentity.GetCurrent())
            {
                if (!IsTokenRestricted(identity.Token) ||
                    new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new UnauthorizedAccessException();
                using (var restricted = Restrict(identity, taskSid))
                {
                    SafeFileHandle impersonation;
                    Require(DuplicateToken(restricted, 2 /* SecurityImpersonation */, out impersonation));
                    using (impersonation) Require(SetThreadToken(IntPtr.Zero, impersonation));
                }
            }
            using (var active = WindowsIdentity.GetCurrent(true))
            {
                if (active == null || !IsTokenRestricted(active.Token)) throw new UnauthorizedAccessException();
                IntPtr data = Marshal.AllocHGlobal(1024);
                try
                {
                    int returned;
                    Require(GetTokenInformation(active.Token, 11 /* TokenRestrictedSids */, data, 1024, out returned));
                    if (Marshal.ReadInt32(data) != 1 ||
                        !taskSid.Equals(new SecurityIdentifier(Marshal.ReadIntPtr(data, IntPtr.Size))))
                        throw new UnauthorizedAccessException();
                }
                finally { Marshal.FreeHGlobal(data); }
            }
        }
#else
        internal static SafeFileHandle BootstrapToken(SecurityIdentifier taskSid, SecurityIdentifier scratch = null)
        {
            using (var identity = WindowsIdentity.GetCurrent())
            {
                if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new FileGrantException("请用普通权限运行轻境后再创建文件任务。");
                var restrictions = new System.Collections.Generic.List<SecurityIdentifier>
                {
                    taskSid, new SecurityIdentifier("S-1-5-12"),
                    new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                    new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null)
                };
                if (scratch != null) restrictions.Add(scratch);
                var token = Restrict(identity, restrictions.ToArray());
                try
                {
                    // Restrict new kernel objects to SYSTEM, this user and this task.
                    // Changing the child token's default DACL never edits its parent's token.
                    var acl = new RawSecurityDescriptor("D:(A;;GA;;;SY)(A;;GA;;;" +
                        identity.User.Value + ")(A;;GA;;;" + taskSid.Value + ")").DiscretionaryAcl;
                    var bytes = new byte[acl.BinaryLength];
                    acl.GetBinaryForm(bytes, 0);
                    IntPtr ptr = Marshal.AllocHGlobal(bytes.Length);
                    try
                    {
                        Marshal.Copy(bytes, 0, ptr, bytes.Length);
                        Require(SetTokenInformation(token, 6 /* TokenDefaultDacl */, ref ptr, IntPtr.Size));
                    }
                    finally { Marshal.FreeHGlobal(ptr); }
                    return token;
                }
                catch { token.Dispose(); throw; }
            }
        }
#endif
    }
}
