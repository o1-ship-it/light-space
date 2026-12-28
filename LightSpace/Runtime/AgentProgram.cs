using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace LightSpace
{
    // This program has no interactive UI, public launch API, shell, elevation
    // path or free-form file argument. Only its fixed per-task parent can
    // send a request, and only after job enrollment and the boot checks.
    internal static class AgentProgram
    {
        [DllImport("kernel32.dll")] private static extern uint SetErrorMode(uint mode);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] private static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool assigned);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafePipeHandle CreateFile(string name, uint access, int share, IntPtr sa, int creation, uint flags, IntPtr template);
        [DllImport("advapi32.dll")] private static extern bool GetTokenInformation(IntPtr token, int type,
            out int data, int bytes, out int returned);

        internal static bool Standard(SecurityIdentifier expected)
        {
            using (var me = WindowsIdentity.GetCurrent())
            {
                int elevation, used;
                // A filtered administrator token must not qualify as a standard account.
                return expected == me.User && !me.IsSystem && !me.IsAnonymous && !me.IsGuest &&
                    !new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator) &&
                    GetTokenInformation(me.Token, 18, out elevation, 4, out used) && used == 4 && elevation == 1;
            }
        }

        [MTAThread]
        private static int Main(string[] args)
        {
            SetErrorMode(0x8003);
            int stage = 10;
            try
            {
                Guid key;
                uint owner;
                if (args.Length != 4 || !Guid.TryParseExact(args[0], "N", out key) ||
                    !UInt32.TryParse(args[1], out owner) || owner == 0) return stage;
                stage = 11;
                var expected = new SecurityIdentifier(args[2]);
                if (!Standard(expected) || !String.Equals(AgentIdentity.Name, Environment.UserName, StringComparison.OrdinalIgnoreCase)) return stage;
                stage = 12;
                PrivateStation.VerifyCurrent(args[3]);
                stage = 13;
                string root = AppDomain.CurrentDomain.BaseDirectory;
                if (!String.Equals(Path.Combine(root, AgentFolder.Work, "Temp"),
                    Path.GetTempPath().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return stage;
                stage = 14;
                // Open only data, attributes and synchronize rights. GENERIC_WRITE
                // on a pipe also grants FILE_CREATE_PIPE_INSTANCE, which is not needed.
                using (var raw = CreateFile(@"\\.\pipe\" + AgentChannel.PipeName(key), 0x100083, 0,
                    IntPtr.Zero, 3, 0x40030000, IntPtr.Zero)) // OVERLAPPED + SQOS_PRESENT + IDENTIFICATION
                {
                    if (raw.IsInvalid) return (stage << 16) | Marshal.GetLastWin32Error();
                    using (var client = new NamedPipeClientStream(PipeDirection.InOut, true, true, raw))
                    {
                        using (var watchdog = new Timer(delegate { Environment.Exit(19); }, null, 15000, Timeout.Infinite))
                        {
                            stage = 15;
                            uint pid;
                            bool enrolled;
                            if (!DesktopNative.GetNamedPipeServerProcessId(client.SafePipeHandle, out pid) ||
                                pid != owner || Wire.Read(client, 64) != "LightSpace/3" ||
                                !IsProcessInJob(GetCurrentProcess(), IntPtr.Zero, out enrolled) || !enrolled) return stage;
                            stage = 16;
                            AgentFolder.ExerciseAccess();
                            stage = 17;
                            PrivateStation.VerifyCurrent(args[3]);
                            Wire.Write(client, expected.Value, 256);
                        }
                        stage = 18;
                        // The worker never discovers proxy settings, PAC or RAS
                        // connections from either user's profile. Explicit HTTP
                        // routes are scoped to an individual, approved request.
                        System.Net.WebRequest.DefaultWebProxy = null;
                        AgentService.Run(client, args[3]);
                    }
                }
                return 0;
            }
            catch (Exception error)
            {
                // Stage plus a numeric Win32/HRESULT suffix only. Never write
                // a path, a file name or an exception body across the boundary.
                return (stage << 16) | (error.HResult & 0xffff);
            }
        }
    }
}
