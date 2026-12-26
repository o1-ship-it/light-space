using System;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;

namespace LightSpace
{
    // Explicit, optional research check. These two public Microsoft reference articles are the
    // only addresses used. Never read the default browser, cookies, clipboard or user windows.
    internal static class DocumentationCheck
    {
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        private static readonly string[] Articles = {
            "https://learn.microsoft.com/en-us/windows/win32/winstation/desktops",
            "https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects"
        };

        // Opt in to a fixed route and two public documents. A rejected request
        // never changes the route or switches to the current account.
        internal static int RunAgent(bool shareProxy)
        {
            try
            {
                using (var space = new Workspace(new Options { Kind = SpaceKind.Reader,
                    UseAgent = true, ShareLocalProxy = shareProxy, Pages = (string[])Articles.Clone() }))
                {
                    if (!space.IsAgent) throw new InvalidOperationException("Wrong execution identity");
                    for (int i = 0; i < Articles.Length; i++)
                    {
                        if (i > 0) space.ShowPage(i + 1);
                        int? next;
                        string text = space.ReadChunk(0, out next);
                        var frame = space.Capture();
                        if (text.Length < 500 || text.IndexOf(i == 0 ? "input desktop" : "job object",
                            StringComparison.OrdinalIgnoreCase) < 0 || frame.Width != 1152 || frame.Height != 800)
                            throw new InvalidOperationException("Article content or preview missing");
                        Console.WriteLine("PASS: independent Microsoft Learn article {0}, first chunk {1} characters, frame {2} x {3}",
                            i + 1, text.Length, frame.Width, frame.Height);
                    }
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Independent documentation retrieval unverified: " + ex.Message);
                return 1;
            }
        }

        internal static int Run(bool viaLocalProxy)
        {
            IntPtr before = GetForegroundWindow();
            try
            {
                Console.WriteLine("Manager TLS selection: " + ServicePointManager.SecurityProtocol);
                string[] articles = Articles;
                var time = Stopwatch.StartNew();
                using (var task = new BrowserTask(articles, System.Threading.CancellationToken.None, viaLocalProxy))
                {
                    for (int i = 0; i < articles.Length; i++)
                    {
                        if (i != 0) task.Open(i);
                        bool found = task.Text.IndexOf(i == 0 ? "input desktop" : "job object", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!found || task.Text.Length < 500) throw new Exception("Relevant material not found in the extracted text");
                        Console.WriteLine("PASS: Microsoft Learn article {0}; extracted {1} characters; truncated={2}; time={3} ms",
                            i + 1, task.Text.Length, task.Truncated, time.ElapsedMilliseconds);
                        time.Restart();
                    }
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Documentation retrieval unverified: " + ex.GetType().Name + " " + ex.Message);
                return 1;
            }
            finally { Console.WriteLine("Foreground handle unchanged: " + (GetForegroundWindow() == before)); }
        }
    }
}
