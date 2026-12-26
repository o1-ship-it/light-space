using System;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace LightSpace
{
    // No launch, logon, account creation, deletion or password display in this diagnostic.
    internal static class AccountPreflight
    {
        private static void Check(bool ok) { if (!ok) throw new Exception("Account preflight failed."); }

        private static int Main()
        {
            try
            {
                var op = AgentIdentity.Operator;
                Check(!String.IsNullOrEmpty(AgentIdentity.UsersGroup()));
                var sddl = "O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;" + op.Value + ")";
                var acl = new RawSecurityDescriptor(sddl);
                Check(acl.Owner == AgentIdentity.Admins && acl.DiscretionaryAcl.Count == 3);
                Check(Marshal.SizeOf(typeof(IntPtr)) == 8);
                for (int i = 0; i < 10; i++)
                {
                    byte[] clear = AccountSetup.Generate();
                    try
                    {
                        Check(clear.Length == 82 && clear[80] == 0 && clear[81] == 0);
                        for (int j = 0; j < 80; j += 2) Check(clear[j] >= 33 && clear[j] <= 126 && clear[j + 1] == 0);
                        var entropy = AgentIdentity.Entropy(op, Guid.NewGuid().ToString("N"));
                        var test = ProtectedData.Protect(clear, entropy, DataProtectionScope.CurrentUser);
                        var unsealed = ProtectedData.Unprotect(test, entropy, DataProtectionScope.CurrentUser);
                        Check(unsealed.SequenceEqual(clear));
                        Array.Clear(unsealed, 0, unsealed.Length);
                        entropy[0] ^= 1;
                        bool rejected = false;
                        try { ProtectedData.Unprotect(test, entropy, DataProtectionScope.CurrentUser); }
                        catch (CryptographicException) { rejected = true; }
                        Check(rejected);
                    }
                    finally { Array.Clear(clear, 0, clear.Length); }
                }
                Console.WriteLine("PASS fixed descriptor, local group lookup, generated test data and DPAPI roundtrip / binding");
                var existing = AgentIdentity.Lookup();
                bool admin;
                using (var id = WindowsIdentity.GetCurrent()) admin = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                Console.WriteLine("Operator elevated: " + admin);
                Console.WriteLine("Account present: " + (existing != null) + " / local binding ready: " + AgentIdentity.IsReady);
                if (existing != null && !AgentIdentity.IsReady) { AgentIdentity.Load(); return 1; }
                return 0;
            }
            catch (Exception ex) { Console.WriteLine(ex.GetType().Name + " " + ex.Message); return 1; }
        }
    }
}
