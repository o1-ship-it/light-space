using System;
using System.Drawing;
using System.Text;
using System.Threading;

namespace LightSpace
{
    // Purely synthetic. Never launch Edge, resolve a name, or acquire desktop pixels.
    internal static class AgentReaderTests
    {
        private static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
        }

        private static void Reject<T>(Action action, string message) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new Exception(message);
        }

        private static int Changes(Bitmap a, Bitmap b)
        {
            Check(a.Size == new Size(1152, 800) && a.Size == b.Size, "Wrong static frame size");
            int differences = 0;
            for (int y = 100; y < 730; y += 4)
                for (int x = 150; x < 980; x += 4)
                    if (a.GetPixel(x, y) != b.GetPixel(x, y)) differences++;
            return differences;
        }

        internal static void Run()
        {
            var cancel = new CancellationToken(true);
            var proxy = BrowserTask.EnvironmentRoute("http://127.0.0.1:8080", "");
            string[] online = { "https://fixture.invalid/a", "https://fixture.invalid/b" };
            var selected = BrowserTask.SelectRoute(online, proxy);
            Check(selected.Address.Equals(System.Net.IPAddress.Loopback) && selected.Port == 8080, "Incorrect loopback selection");
            Reject<InvalidOperationException>(() => BrowserTask.EnvironmentRoute("http://127.0.0.1:8080", "*"), "Ignored NO_PROXY");
            foreach (var bad in new[] { "http://127.0.0.1:8888/x", "http://localhost:80", "https://127.0.0.1:80",
                "http://host.invalid", "http://user@127.0.0.1:8118", "http://127.0.0.2:8080" })
                Reject<InvalidOperationException>(() => BrowserTask.EnvironmentRoute(bad, ""), "Invalid route was accepted");
            Reject<ArgumentException>(() => new BrowserTask(online, textOnly: true,
                approvedRoute: new System.Net.IPEndPoint(System.Net.IPAddress.Parse("192.0.2.1"), 3128)), "Remote route accepted");
            string[] offline = new string[0];
            Reject<ArgumentException>(() => new BrowserTask(offline, proxy: true, textOnly: true), "Accepted host proxy");
            Reject<ArgumentException>(() => new BrowserTask(new[] { "file:///C:/" }, textOnly: true), "Accepted file URL");
            Reject<OperationCanceledException>(() => new BrowserTask(offline, cancel, textOnly: true), "Ignored cancellation");
#if READER_BRIDGE
            var previous = BrowserTask.TestResolver;
            try
            {
                bool checkedHost = false;
                BrowserTask.TestResolver = host =>
                {
                    checkedHost = host == "fixture.invalid";
                    return System.Threading.Tasks.Task.FromResult(new[] { System.Net.IPAddress.Loopback });
                };
                Reject<InvalidOperationException>(() => new BrowserTask(new[] { "https://fixture.invalid/" }, textOnly: true),
                    "Accepted a non-public synthetic DNS answer");
                Check(checkedHost, "Skipped address validation");
            }
            finally { BrowserTask.TestResolver = previous; }
#endif
            var task = new BrowserTask(offline, textOnly: true);
            using (task)
            using (var first = task.Capture())
            {
                Check(task.IsValid && task.Count == 2 && task.Current == 0 && task.Scrollable, "Wrong offline article");
                Check(task.Text.Contains("静态阅读") && task.Text.Contains("独立阅读室") && !task.Text.Contains("Edge"),
                    "Incorrect renderer label");
                Check(task.Scroll(100) && task.Position == 100 && !task.Scroll(100), "Scroll position was not measured");
                using (var end = task.Capture()) Check(Changes(first, end) > 200, "No change after scrolling");
                Reject<ArgumentException>(() => task.Scroll(101), "Accepted invalid percent");
                Reject<ArgumentException>(() => task.Open(2), "Accepted an unauthorized document");
                Reject<OperationCanceledException>(() => task.Open(1, cancel), "Opened after cancellation");
                Check(task.Current == 0 && task.Position == 100, "Failed navigation changed the page");
                task.Open(1);
                Check(task.Text.Contains("城市观察") && task.Current == 1 && task.Position == 0, "Second article missing");
                using (var second = task.Capture()) Check(Changes(first, second) > 200, "No change after navigation");
                task.Open(0);
                using (var again = task.Capture()) Check(Changes(first, again) == 0, "First page did not reset");
            }
            Check(!task.IsValid, "Disposed task remained valid");
            Reject<ObjectDisposedException>(() => task.Capture(), "Captured after disposal");

            const string html = @"<!DOCTYPE html><head><title>omit</title></head><body><!--omit-->
                <nav>omit</nav><p hidden><p>omit</p>omit</p><style>omit</style>
                <script>if(a<b) omit();</SCRIPT><iframe>omit</iframe><form>omit</form>
                <div aria-hidden='true'><b>omit</b></div><h1>示例</h1>
                <p data-value='>omit' onclick='omit()'>A &amp; B <a href='https://omit.invalid'>link</a></p>
                <pre>&lt;script&gt;literal&lt;/script&gt;</pre><p>前&#x202e;后 1<2</p><script>omit";
            var parsed = new StaticReader(html, "fixture.invalid", 1, 1, CancellationToken.None);
            Check(!parsed.Text.Contains("omit") && parsed.Text.Contains("A & B link") &&
                parsed.Text.Contains("<script>literal</script>") && parsed.Text.Contains("前后 1<2"), "Unsafe text extraction");
            Check(!parsed.Scrollable && !parsed.Scroll(100) && parsed.Position == 0, "Scrolled a short article");
            Reject<InvalidOperationException>(() => new StaticText("<script>empty</script>", CancellationToken.None),
                "Reported success without readable content");
            var longRun = new StaticText(new string('字', 119999) + "\ud83d\ude00", CancellationToken.None);
            Check(longRun.Truncated && longRun.Blocks[0].Value.Length == 119999, "Split a surrogate when clipping");
            var repeated = new StringBuilder();
            for (int i = 0; i < 3001; i++) repeated.Append("<p>paragraph</p>");
            var many = new StaticText(repeated.ToString(), CancellationToken.None);
            Check(many.Truncated && many.Blocks.Count == 3000, "Missing bounded block count");
            Console.WriteLine("PASS: static reader, inert markup, bounds, cancellation, exact pixels and scroll.");
        }
    }
}
