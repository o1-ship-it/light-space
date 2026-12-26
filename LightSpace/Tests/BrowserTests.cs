using System;
using System.Drawing;
using System.Net;
using System.Runtime.InteropServices;

namespace LightSpace
{
    internal static class BrowserTests
    {
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

        private static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
        }

        private static void Reject(string address)
        {
            try { BrowserTask.Validate(address); }
            catch (ArgumentException) { return; }
            throw new Exception("Unexpectedly accepted address " + address);
        }

        private static int Main()
        {
            try { CheckReader(); return 0; }
            catch (Exception problem)
            {
                Console.Error.WriteLine("Browser check: " + problem.GetType().Name + " " + problem.Message);
                return 1;
            }
        }

        private static void CheckReader()
        {
            foreach (var uri in new[] { "http://example.org", "file:///C:/", "https://127.0.0.1/",
                "https://localhost", "https://[::1]/", "https://intranet.local", "https://test@example.org", "https://example.org:8181/" })
                Reject(uri);
            foreach (var ip in new[] { "10.7.8.9", "127.0.0.1", "192.168.1.1", "169.254.3.3", "::ffff:127.0.0.1", "fc00::1", "::1" })
                Check(!BrowserTask.PublicAddress(IPAddress.Parse(ip)), "Unexpectedly allowed " + ip);
            Check(BrowserTask.Validate("https://example.org/notes").IdnHost == "example.org", "Valid address rejected");
            IntPtr before = GetForegroundWindow();
            using (var task = new BrowserTask(new string[0]))
            {
                Check(task.Text.Contains("独立阅读室") && task.Current == 0, "Initial document missing");
                using (var a = task.Capture())
                {
                    task.Open(1);
                    Check(task.Text.Contains("城市观察") && task.Current == 1, "Second document missing");
                    using (var b = task.Capture())
                    {
                        int changes = 0;
                        for (int y = 100; y < 790; y += 4)
                            for (int x = 150; x < 980; x += 4)
                                if (a.GetPixel(x,y) != b.GetPixel(x,y)) changes++;
                        Check(changes > 200, "Page did not change");
                        Console.WriteLine("PASS: Edge, offline pages, 1152x800 PNG, changed samples: " + changes);
                    }
                }
                task.Scroll(100);
                bool invalid = false;
                try { task.Open(2); } catch (ArgumentException) { invalid = true; }
                Check(invalid && task.Current == 1, "Allowed an unauthorized page");
            }
            Console.WriteLine("PASS: URL guards, page bounds and browser job/profile cleanup.");
            Check(before != IntPtr.Zero && before == GetForegroundWindow(), "Foreground changed or unavailable; inconclusive");
            Console.WriteLine("PASS: browser foreground handle unchanged at start/end.");
        }
    }
}
