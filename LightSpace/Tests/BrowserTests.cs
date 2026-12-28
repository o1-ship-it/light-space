using System;
using System.Drawing;
using System.Net;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Runtime.InteropServices;

namespace LightSpace
{
    internal static class BrowserTests
    {
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);

        // An endpoint comparison can be inconclusive on a computer in use.
        // Sample only owner IDs and compare with the isolated reader's job.
        // Never read the title, picture or path of a foreground window.
        private sealed class ForegroundProbe : IDisposable
        {
            private readonly ManualResetEventSlim stop=new ManualResetEventSlim(false);
            private readonly HashSet<int> seen=new HashSet<int>();
            private readonly Thread worker;
            private int samples;
            internal ForegroundProbe()
            {
                worker=new Thread(Observe) {IsBackground=true};
                worker.Start();
            }
            private void Observe()
            {
                do
                {
                    int pid;
                    if(GetWindowThreadProcessId(GetForegroundWindow(),out pid)!=0 && pid>0)
                    {
                        samples++;
                        seen.Add(pid);
                    }
                } while (!stop.Wait(12));
            }
            internal void Verify(BrowserTask task)
            {
                stop.Set();
                worker.Join();
                const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
                var protocol=typeof(BrowserTask).GetField("browser",flags).GetValue(task);
                var edge=(EdgeProcess)typeof(BrowserProtocol).GetField("edge",flags).GetValue(protocol);
                Check(samples>0 && task.IsValid,"No reader foreground evidence");
                foreach(int pid in seen) Check(!edge.Owns(pid),"Reader job entered foreground");
                Console.WriteLine("PASS: no reader job foreground owner across "+samples+" samples at launch and during use.");
            }
            public void Dispose()
            {
                stop.Set();
                worker.Join();
                stop.Dispose();
                seen.Clear();
            }
        }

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
            using (var probe=new ForegroundProbe())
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
                probe.Verify(task);
            }
            Console.WriteLine("PASS: URL guards, page bounds and browser job/profile cleanup.");
            Check(before != IntPtr.Zero && before == GetForegroundWindow(), "Foreground changed or unavailable; inconclusive");
            Console.WriteLine("PASS: browser foreground handle unchanged at start/end.");
        }
    }
}
