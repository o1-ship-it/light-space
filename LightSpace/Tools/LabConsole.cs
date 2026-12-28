using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace LightSpace
{
    // Embedded privately in the worker. Runs *inside* the one-process restricted
    // job, never in the manager or in the IPC service. No command line or path.
    internal static class LabConsole
    {
        [DllImport("advapi32.dll")]
        private static extern bool IsTokenRestricted(IntPtr token);

        private static int Main()
        {
            using (var identity = WindowsIdentity.GetCurrent())
            {
                if (!IsTokenRestricted(identity.Token) ||
                    !Environment.UserName.Equals("LightSpaceAgent", StringComparison.OrdinalIgnoreCase) ||
                    !Console.IsInputRedirected || !Console.IsOutputRedirected || !Console.IsErrorRedirected) return 125;
            }
            // Framework defaults to the legacy console code page even when
            // redirected. Set the readers/writers on this process only.
            var utf8 = new UTF8Encoding(false);
            Console.SetIn(new StreamReader(Console.OpenStandardInput(), utf8));
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });
            Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
            return AppDomain.CurrentDomain.ExecuteAssembly(Path.Combine(Environment.CurrentDirectory, "solution.exe"));
        }
    }
}
