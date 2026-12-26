using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace LightSpace
{
    // Only exercises the fresh offline reader. No web, file, or loopback URL is opened.
    internal static class ReaderSafetyTests
    {
        private static int observations;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetUserObjectInformation(IntPtr desktop, int code, out int status, int length, out int needed);

        private static T Field<T>(object value, string name)
        {
            return (T)value.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(value);
        }

        private static void Check(bool ok, string title)
        {
            if (!ok) throw new Exception(title);
            Console.WriteLine("PASS: " + title);
        }

        private static void Observe(bool ok, string title)
        {
            if (!ok) observations++;
            Console.WriteLine((ok ? "PASS: " : "REVIEW: ") + title);
        }

        private static void Policy()
        {
            // URI construction and IP parsing only. Never pass these strings to the reader.
            foreach (var s in new[] { "http://example.test/", "https://127.0.0.1/", "https://example.local/",
                "https://example.test:8443/", "https://sample@example.test/", "file:///fixture" })
            {
                bool rejected = false;
                try { BrowserTask.Validate(s); } catch (ArgumentException) { rejected = true; }
                if (!rejected) throw new Exception("Unexpectedly accepted fixture URI");
            }
            Check(BrowserTask.Validate("https://example.test/").Port == 443, "URI validation without DNS");
            var site = new Uri("https://example.test/");
            foreach (var url in new[] { "http://example.test:8080/", "https://127.0.0.1:8000/", "http://user@127.0.0.1:8000/",
                "http://192.168.0.1/", "http://127.0.0.1/path" })
            {
                bool refused = false;
                try { BrowserTask.CheckProxy(site, new WebProxy(url)); }
                catch (InvalidOperationException) { refused = true; }
                if (!refused) throw new Exception("Invalid proxy was accepted");
            }
            Check(BrowserTask.CheckProxy(site, new WebProxy("http://127.0.0.1:9000")).Equals(new IPEndPoint(IPAddress.Loopback, 9000)),
                "numeric loopback only; no remote or credential-bearing proxy");
            Check(new[] { "198.18.1.2", "198.19.1.2", "2001:2::2" }.All(x => BrowserTask.SyntheticRoute(IPAddress.Parse(x)) &&
                !BrowserTask.PublicAddress(IPAddress.Parse(x))), "benchmark ranges never eligible for direct routing");
            Check(new[] { "127.0.0.1", "10.1.2.3", "172.16.0.1", "192.168.0.1", "169.254.1.2", "100.64.0.1",
                "192.0.2.1", "198.51.100.1", "203.0.113.1", "::1", "::ffff:127.0.0.1", "fc00::1",
                "fe80::1", "2001:db8::1" }.All(ip => !BrowserTask.PublicAddress(IPAddress.Parse(ip))),
                "local, mapped, link-local and reserved fixture addresses denied");
        }

        private static void Article()
        {
            using (var task = new BrowserTask(new string[0]))
            {
                var cache = Field<Dictionary<int, string>>(task, "documents");
                var cdp = Field<BrowserProtocol>(task, "browser");
                var edge = Field<EdgeProcess>(cdp, "edge");
                int input, needed;
                Check(GetUserObjectInformation(Field<IntPtr>(edge, "desktop"), 6, out input, sizeof(int), out needed) &&
                    input == 0, "created desktop is not the input desktop");
                // Contents are embedded in the test assembly. There are no external resource references.
                cache[1] = @"<article><h1>模拟阅读</h1><p>文本标记 &lt;正文&gt;</p>
                    <script>window.readerFixtureRan=true</script>
                    <p hidden>不应出现</p><form><p>不应出现</p></form>
                    <iframe srcdoc='内嵌模拟文字'></iframe><a href='#local'>段内标记</a></article>";
                task.Open(1);
                Check(task.Text.Contains("文本标记 <正文>") && !task.Text.Contains("不应出现"),
                    "offline text rendered and hidden fields removed");
                var result = cdp.Evaluate(@"String(location.href==='about:blank' && !navigator.onLine &&
                    !window.readerFixtureRan && !document.querySelector('script,iframe,form,img,object,a') &&
                    !performance.getEntriesByType('resource').some(x=>/^https?:/i.test(x.name)))");
                Check(result == "true", "offline tab, inert fixture and no HTTP resources recorded by that document");
                using (var frame = task.Capture())
                    Check(frame.Width == 1152 && frame.Height == 800, "reader screenshot shape");
                string previous = task.Text;
                cache[0] = "<article><div hidden>空白示例</div></article>";
                bool rejected = false;
                try { task.Open(0); } catch (InvalidOperationException) { rejected = true; }
                Check(rejected && task.Current == 1 && task.Text == previous && cdp.Evaluate("document.body.innerText").Contains("文本标记"),
                    "empty page rejected without replacing the previous view");
                bool scrollRejected = false;
                try { task.Scroll(75); } catch (InvalidOperationException) { scrollRejected = true; }
                var stationary = cdp.Evaluate("String(scrollY===0 && document.documentElement.scrollHeight<=innerHeight)");
                Observe(scrollRejected || stationary != "true" || task.Position == 0,
                    "stationary short article should not claim progress (position " + task.Position + ")");
                cache[0] = "<article><h1>长文</h1><p>" + new String('甲', 120000) + "末段标记</p></article>";
                bool lengthRejected = false;
                try { task.Open(0); } catch (InvalidOperationException) { lengthRejected = true; }
                var truncated = typeof(BrowserTask).GetProperty("Truncated", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                Observe(lengthRejected || task.Text.Contains("末段标记") || task.Text.Contains("截断") ||
                    (truncated != null && Equals(true, truncated.GetValue(task, null))),
                    "long article includes its tail or explicitly discloses truncation");
            }
        }

        private static bool CleanupError(EdgeProcess edge)
        {
            try { edge.Dispose(); return false; }
            catch (IOException) { return true; }
            catch (InvalidOperationException) { return true; }
        }

        private static void CleanupState()
        {
            // Only exercise the folder-cleanup branch. No process or job handles belong to this fixture.
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ReaderFixture-" + Guid.NewGuid().ToString("N"));
            string file = Path.Combine(path, "locked.txt");
            var edge = (EdgeProcess)FormatterServices.GetUninitializedObject(typeof(EdgeProcess));
            typeof(EdgeProcess).GetField("folder", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(edge, path);
            Directory.CreateDirectory(path);
            try
            {
                using (new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    Check(CleanupError(edge) && File.Exists(file), "locked synthetic profile reports failed first cleanup");
                    Check(CleanupError(edge), "cleanup error also visible on repeated Dispose");
                }
            }
            finally
            {
                File.Delete(file);
                Directory.Delete(path);
            }
        }

#if READER_BRIDGE
        private static void Interruptions()
        {
            var entered = new ManualResetEventSlim();
            var blocked = new TaskCompletionSource<IPAddress[]>();
            BrowserTask.TestResolver = delegate { entered.Set(); return blocked.Task; };
            try
            {
                using (var owner = new Coordinator())
                {
                    var abort = Task.Run(() =>
                    {
                        try { owner.Start(new Options { Kind = SpaceKind.Reader, Pages = new[] { "https://example.test/entry" } }); }
                        catch (OperationCanceledException) { return true; }
                        return false;
                    });
                    Check(entered.Wait(10000), "startup reached synthetic DNS wait");
                    owner.Stop("取消阅读");
                    Check(abort.Wait(6000) && abort.Result && owner.State().Space == null && !owner.State().Starting &&
                        !owner.State().Stopping && !owner.State().CleanupFailed, "stop while starting interrupts DNS and releases browser");

                    owner.Start(new Options { Kind = SpaceKind.Reader });
                    var workspace = owner.State().Space;
                    var reader = Field<BrowserTask>(workspace, "reader");
                    var address = BrowserTask.Validate("https://example.test/offline");
                    typeof(BrowserTask).GetField("addresses", BindingFlags.NonPublic | BindingFlags.Instance)
                        .SetValue(reader, new Uri[] { address, address });
                    var client = new Connection();
                    owner.Invoke(client, "request_access", new Dictionary<string, object>());
                    owner.Authorize(client.Code, Rights.Navigate, false);
                    foreach (bool pause in new[] { true, false })
                    {
                        entered.Reset();
                        var run = Task.Run(() => owner.Invoke(client, "open_page", new Dictionary<string, object> {
                            { "workspace_id", workspace.Id }, { "page", 2 }
                        }));
                        Check(entered.Wait(3000), "in-flight synthetic lookup reached");
                        if (pause) owner.Pause(true); else owner.Revoke(client.Code);
                        Check(run.Wait(3000) && !owner.CanDeliver(client) && workspace.Page == 1 &&
                            !owner.State().Busy && workspace.Valid, (pause ? "pause" : "revoke") + " cancels lookup without changing article");
                        owner.Pause(false);
                    }
                    owner.Stop("结束模拟阅读");
                    Check(!owner.State().CleanupFailed, "interrupted reader cleanup");
                }
            }
            finally
            {
                BrowserTask.TestResolver = null;
                blocked.TrySetResult(new IPAddress[0]);
                entered.Dispose();
            }
        }

        // Use this variant only with the dedicated test manager (轻境.exe) and its sibling test connector.
        private static void SlowStop()
        {
            using (var owner = new Coordinator())
            using (var server = new AccessServer(owner))
            using (var client = new Client())
            {
                owner.Start(new Options { Kind = SpaceKind.Reader });
                Check(SpinWait.SpinUntil(() => server.Available, 3000), "local test pipe ready");
                string code = (string)client.Tool("request_access", new { })["code"];
                owner.Authorize(code, Rights.Navigate | Rights.Stop, false);
                var space = owner.State().Space;
                var id = space.Id;
                Check(Equals(Wire.Field(client.Raw("read_page", new { workspace_id = id, offset = 0 }), "isError"), true) &&
                    Equals(Wire.Field(client.Raw("capture_workspace", new { workspace_id = id }), "isError"), true),
                    "navigation alone grants no text or frame read");
                Check(Equals(client.Tool("open_page", new { workspace_id = id, page = 2 })["opened"], true),
                    "selected offline article opened by ordinal");
                var reader = Field<BrowserTask>(space, "reader");
                var gate = Field<object>(reader, "gate");
                Dictionary<string, object> reply = null;
                Exception failure = null;
                var session = new Thread(new ThreadStart(delegate
                {
                    try { reply = client.Raw("stop_workspace", new { workspace_id = id }); }
                    catch (Exception ex) { failure = ex; }
                })) { IsBackground = true };
                // Simulate slow teardown on our own reader without changing the machine or using a real URL.
                lock (gate)
                {
                    session.Start();
                    Check(SpinWait.SpinUntil(() => owner.State().Stopping, 3000), "stop pending");
                    Thread.Sleep(700);
                }
                Check(session.Join(6000) && failure == null, "connector returned from stop");
                Check(SpinWait.SpinUntil(() => !owner.State().Stopping, 6000) &&
                    !owner.State().CleanupFailed && owner.State().Space == null, "manager confirms cleanup");
                var text = (string)((Dictionary<string, object>)((object[])reply["content"])[0])["text"];
                var receipt = !Equals(Wire.Field(reply, "isError"), true) ? Wire.Decode(text) : null;
                Observe(Equals(Wire.Field(receipt, "stopped"), true) && Equals(Wire.Field(receipt, "cleanupConfirmed"), true),
                    "slow stop acknowledgement: " + text);
            }
        }
#endif

        internal static int Main(string[] args)
        {
            try
            {
                // Keep profiles in this test's output directory. Changes affect this process only.
                string root = AppDomain.CurrentDomain.BaseDirectory;
                Environment.SetEnvironmentVariable("TEMP", root, EnvironmentVariableTarget.Process);
                Environment.SetEnvironmentVariable("TMP", root, EnvironmentVariableTarget.Process);
                Policy();
                CleanupState();
                Article();
#if READER_BRIDGE
                SlowStop();
                Interruptions();
#endif
                Console.WriteLine("Review observations: " + observations);
                return observations == 0 ? 0 : 2;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}
