using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace LightSpace
{
    // Only this per-task helper changes its own process binding. It stays
    // blocked on a private pipe so a manager crash also releases the task tree.
    // The manager never joins this station. No WinSta0 or Default DACL edits.
    internal sealed class PrivateStation : IDisposable
    {
        private Process builder;
        internal AgentFolder Folder { get; private set; }
        internal string DesktopPath { get; private set; }
        private int disposed;
        internal bool IsValid
        {
            get
            {
                var proc = builder;
                try { return Volatile.Read(ref disposed) == 0 && proc != null && !proc.HasExited; }
                catch (InvalidOperationException) { return false; }
            }
        }

        internal PrivateStation(SecurityIdentifier target, bool files, bool lab = false, bool frameworkMessages = false)
        {
            if (frameworkMessages && (files || lab)) throw new ArgumentException("不能为此类任务启用消息兼容。");
            if (target == null || target == AgentIdentity.Operator) throw new InvalidOperationException("必须使用独立账户。");
            var exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "LightSpace.Station.exe");
            if (!File.Exists(exe)) throw new InvalidOperationException("缺少轻境后台桌面组件。");
            try
            {
                builder = Process.Start(new ProcessStartInfo(exe, files ? "--files" : lab ? "--lab" : frameworkMessages ? "--gui-messages" : "")
                {
                    UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                    RedirectStandardInput = true, RedirectStandardOutput = true
                });
                var line = builder.StandardOutput.ReadLineAsync();
                if (!line.Wait(10000)) throw new TimeoutException("后台窗口站启动超时。");
                var parts = (line.Result ?? "").Split('|');
                DesktopPath = parts[0];
                Guid id, challenge;
                if (parts.Length != 3 || !ValidName(DesktopPath) ||
                    !Guid.TryParseExact(parts[1], "N", out id) || !Guid.TryParseExact(parts[2], "N", out challenge))
                {
                    int error;
                    throw new InvalidOperationException("专用窗口站初始化失败，代码 " +
                        (Int32.TryParse(DesktopPath, out error) ? error.ToString() : "未知") + "。");
                }
                Folder = new AgentFolder(target, id, challenge, false);
            }
            catch { Dispose(); throw; }
        }

        private static bool ValidName(string path)
        {
            return path != null && Regex.IsMatch(path,
                @"\AService-0x[0-9a-f]+-[0-9a-f]+\$\\LightSpace_[0-9a-f]{32}\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            var proc = Interlocked.Exchange(ref builder, null);
            if (proc == null) return;
            using (proc)
            {
                try { proc.StandardInput.Close(); } catch (IOException) { }
                if (!proc.WaitForExit(6000))
                {
                    proc.Kill();
                    if (!proc.WaitForExit(2000)) throw new InvalidOperationException("桌面清理进程未退出。");
                }
                if (Folder != null && proc.ExitCode != 0 && Directory.Exists(Folder.Root))
                    Folder.Dispose(); // The helper exited first. Clean this verified task only.
                if (Folder != null && Directory.Exists(Folder.Root))
                    throw new InvalidOperationException("独立任务目录清理未确认。");
            }
        }

        internal static void VerifyCurrent(string expected)
        {
            IntPtr station = GetProcessWindowStation(), desktop = GetThreadDesktop(GetCurrentThreadId());
            if (!ValidName(expected) || !String.Equals(expected, Name(station) + "\\" + Name(desktop), StringComparison.OrdinalIgnoreCase) ||
                !Invisible(station) || !NonInput(desktop)) throw new InvalidDataException("独立窗口站校验未通过。");
        }

        private static string Name(IntPtr handle)
        {
            var label = new StringBuilder(200);
            int used;
            if (handle == IntPtr.Zero || !GetUserObjectInformation(handle, 2, label, label.Capacity * 2, out used) ||
                label.Length == 0 || label.ToString().IndexOf('\\') >= 0) throw new Win32Exception();
            return label.ToString();
        }

        private static bool Invisible(IntPtr station)
        {
            UserFlags flags;
            int used;
            return GetUserObjectInformation(station, 1, out flags, Marshal.SizeOf(typeof(UserFlags)), out used) &&
                used == Marshal.SizeOf(typeof(UserFlags)) && (flags.Flags & 1) == 0; // !WSF_VISIBLE
        }

        private static bool NonInput(IntPtr desktop)
        {
            int bytes, input;
            return GetUserObjectInformation(desktop, 6, out input, sizeof(int), out bytes) && bytes == sizeof(int) && input == 0;
        }

        private static bool Entry(GenericAce item, SecurityIdentifier sid, int mask)
        {
            var ace = item as CommonAce;
            return ace != null && ace.AceType == AceType.AccessAllowed && ace.AccessMask == mask &&
                ace.AceFlags == AceFlags.None && ace.SecurityIdentifier == sid;
        }

        private static bool CheckAcl(IntPtr handle, SecurityIdentifier sid, int mask,
            SecurityIdentifier task, int taskMask)
        {
            uint information = 4;
            byte[] buffer = new byte[4096];
            int used;
            if (!GetUserObjectSecurity(handle, ref information, buffer, buffer.Length, out used)) return false;
            var acl = new RawSecurityDescriptor(buffer, 0).DiscretionaryAcl;
            return acl != null && acl.Count == (task == null ? 1 : 2) && Entry(acl[0], sid, mask) &&
                (task == null || Entry(acl[1], task, taskMask));
        }

        private static IntPtr NewObject(SecurityIdentifier sid, SecurityIdentifier task, string desktop, bool lab, bool frameworkMessages = false)
        {
            // Noninteractive station only: READ_CONTROL, READATTRIBUTES, CREATEDESKTOP,
            // ACCESSGLOBALATOMS and EXITWINDOWS (noninteractive GENERIC_EXECUTE).
            // This machine's CLR would not initialize without both execute bits.
            // No screen, clipboard or desktop-switch permission. Certain GUI
            // toolkits need a message hook in their own event loop. Allow
            // this only at creation of the new, opt-in task desktop. No
            // DF_ALLOWOTHERACCOUNTHOOK, no change to an existing desktop.
            const int hookControl=0x0008;
            int rights = desktop == null ? 0x2006A : 0x200C7 | (frameworkMessages ? hookControl : 0);
            // The file child also carries a unique restricting SID. Grant the
            // second access check just the rights it needs to initialize.
            // Lab-only objects accept low-integrity children. This is a fresh
            // station for this task only. WinSta0 and Default are never changed.
            int taskRights = desktop == null ? 0x20060 : 0x81;
            var descriptor = new RawSecurityDescriptor("D:P(A;;0x" + rights.ToString("X") + ";;;" + sid.Value + ")" +
                (task == null ? "" : "(A;;0x" + taskRights.ToString("X") + ";;;" + task.Value + ")") +
                (lab ? "S:(ML;;NW;;;LW)" : ""));
            byte[] raw = new byte[descriptor.BinaryLength];
            descriptor.GetBinaryForm(raw, 0);
            var pin = GCHandle.Alloc(raw, GCHandleType.Pinned);
            try
            {
                var sa = new Attributes { Size = Marshal.SizeOf(typeof(Attributes)), Security = pin.AddrOfPinnedObject() };
                IntPtr value = desktop == null ? CreateWindowStation(null, 1, rights, ref sa) :
                    CreateDesktop(desktop, IntPtr.Zero, IntPtr.Zero, 0, rights, ref sa);
                if (value == IntPtr.Zero) throw new Win32Exception();
                if (!CheckAcl(value, sid, rights, task, taskRights)) throw new InvalidDataException();
                return value;
            }
            finally { pin.Free(); }
        }

        // Entry point in the separate, non-elevated console helper. A fresh
        // logon LUID gives Windows a unique unnamed station. Imposing a name
        // would require administrator rights, which this runtime never requests.
        private static int Main(string[] args)
        {
            bool files = args.Length == 1 && args[0] == "--files";
            bool lab = args.Length == 1 && args[0] == "--lab";
            bool messages = args.Length==1 && args[0]=="--gui-messages";
            if ((!files && !lab && !messages && args.Length != 0) || !Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
            int stage = 1;
            try
            {
                using (var me = WindowsIdentity.GetCurrent())
                    if (new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator)) return 2;
                using (var lease = AgentIdentity.OpenBinding())
                    return Run(AgentIdentity.ReadBinding(lease, true), files, lab, messages, ref stage);
            }
            catch (Exception ex)
            {
                var native = ex as Win32Exception;
                Console.WriteLine(stage * 100000 + (native == null ? 0 : native.NativeErrorCode));
                return 1;
            }
        }

        private static SafeFileHandle StandardToken(AgentIdentity account)
        {
            return account.WithCredential(delegate(IntPtr secret)
            {
                SafeFileHandle handle;
                if (!LogonUser(AgentIdentity.Name, ".", secret, 2, 0, out handle)) throw new Win32Exception();
                return handle;
            });
        }

        // VS Code protects its local endpoint against access by other users.
        // Only the task account removes this fixed subtree. Never weaken its ACL.
        private static void ClearEndpoint(AgentIdentity account, AgentFolder folder)
        {
            using (var token=StandardToken(account))
            using (var identity=new WindowsIdentity(token.DangerousGetHandle()))
            {
                if (identity.User!=account.Sid || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new UnauthorizedAccessException();
                using (identity.Impersonate()) folder.ClearEndpoint();
            }
        }

        private static int Run(AgentIdentity account, bool files, bool lab, bool messages, ref int stage)
        {
            string path;
            SecurityIdentifier labTask = null;
            using (var token = StandardToken(account))
            using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
            {
                if (identity.User != account.Sid || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new UnauthorizedAccessException();
                using (identity.Impersonate())
                {
                    stage = 2;
                    Guid id = Guid.NewGuid();
                    var task = files || lab ? FileIsolation.TaskSid(id) : null;
                    if (lab) labTask = task;
                    IntPtr station = NewObject(account.Sid, task, null, lab);
                    stage = 3;
                    if (!Invisible(station)) throw new InvalidDataException();
                    if (!SetProcessWindowStation(station)) throw new Win32Exception();
                    stage = 4;
                    IntPtr desktop = NewObject(account.Sid, task, "LightSpace_" + id.ToString("N"), lab, messages);
                    stage = 5;
                    if (!NonInput(desktop)) throw new InvalidDataException();
                    path = Name(station) + "\\" + Name(desktop);
                    if (!ValidName(path)) throw new InvalidDataException();
                }
            }
            // Release the logon token and impersonation before accessing
            // operator files. Never accept a folder or deletion request on stdin.
            stage = 6;
            Guid directory = Guid.NewGuid(), challenge = Guid.NewGuid();
            using (var folder = new AgentFolder(account.Sid, directory, challenge, true, labTask))
            {
                Console.WriteLine(path + "|" + directory.ToString("N") + "|" + challenge.ToString("N"));
                Console.Out.Flush();
                stage = 7;
                // EOF signals both a normal shutdown and an abrupt manager
                // exit. No polling thread, open user handles or system service.
                using (var input = Console.OpenStandardInput())
                    if (!input.ReadAsync(new byte[1], 0, 1).Wait(TimeSpan.FromMinutes(62))) return 3;
                // Only the manager can create files outside work in this generated task.
                if (!files && !lab && File.Exists(Path.Combine(folder.Root,"document","index.js")))
                    ClearEndpoint(account,folder);
            }
            return 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Attributes { internal int Size; internal IntPtr Security; internal int Inherit; }
        [StructLayout(LayoutKind.Sequential)]
        private struct UserFlags { internal int Inherit, Reserved, Flags; }
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool LogonUser(string name, string domain, IntPtr password, int type, int provider, out SafeFileHandle token);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint thread);
        [DllImport("user32.dll")] private static extern IntPtr GetProcessWindowStation();
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowStation(string name, uint flags, int access, ref Attributes security);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool SetProcessWindowStation(IntPtr station);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, int access, ref Attributes security);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetUserObjectSecurity(IntPtr handle, ref uint information, byte[] buffer, int size, out int needed);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder label, int capacity, out int needed);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetUserObjectInformation(IntPtr handle, int index, out int value, int capacity, out int needed);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetUserObjectInformation(IntPtr handle, int index, out UserFlags value, int capacity, out int needed);
    }
}
