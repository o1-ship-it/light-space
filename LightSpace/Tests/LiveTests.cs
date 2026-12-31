using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal static class LiveTests
    {
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        private static void Expect(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException("Live check failed: " + detail);
        }

        private static void Denied(Map result, string error)
        {
            var data = (object[])result["content"];
            string value = (string)((Map)data[0])["text"];
            Expect(Equals(Wire.Field(result, "isError"), true) && data.Length == 1 &&
                value.StartsWith(error + " ", StringComparison.Ordinal), error + " expected, got " + LiveCommon.Clip(value, 100));
        }

        private static Map Scan(Client client, string id)
        {
            var result = client.Tool("inspect_controls", new { workspace_id = id, offset = 0 });
            foreach (Map item in (object[])result["controls"])
            {
                Expect(LiveCommon.IsId((string)item["control_id"]) && !item.ContainsKey("handle") &&
                    !item.ContainsKey("selector") && !item.ContainsKey("key"), "Native references escaped");
            }
            return result;
        }

        private static string Find(Map page, string action, string label)
        {
            var item = ((object[])page["controls"]).Cast<Map>().FirstOrDefault(x =>
                Equals(x["action"], action) && ((string)x["name"]).StartsWith(label, StringComparison.Ordinal));
            Expect(item != null, "Missing " + label);
            return (string)item["control_id"];
        }

        private static byte[] Capture(Coordinator manager, Client client, string id)
        {
            var result = client.Tool("capture_workspace", new { workspace_id = id });
            byte[] data = (byte[])result["png"];
            var local = manager.State().Space.LastFrame;
            Expect(data.SequenceEqual(local.Png), "Preview did not match MCP");
            using (var stream = new MemoryStream(data))
            using (var bitmap = new Bitmap(stream))
            {
                Expect(bitmap.Width == (int)result["width"] && bitmap.Height == (int)result["height"] &&
                    bitmap.Width > 100 && bitmap.Height > 80, "Bad frame geometry");
                var colors = new HashSet<int>();
                for (int y = 0; y < bitmap.Height; y += 5)
                    for (int x = 0; x < bitmap.Width; x += 5)
                        colors.Add(bitmap.GetPixel(x, y).ToArgb());
                Expect(colors.Count > 10, "Blank frame");
            }
            return data;
        }

        private static Options Web(string engine)
        {
            return new Options { Kind = SpaceKind.Browser, Engine = engine, UseAgent = BrowserEngines.Independent(engine) };
        }

        private static void CheckMarker(byte[] bytes, int expected)
        {
            using (var input = new MemoryStream(bytes))
            using (var bitmap = new Bitmap(input))
                Expect((bitmap.GetPixel(bitmap.Width - 50, bitmap.Height - 50).ToArgb() & 0xffffff) == expected,
                    "Capture was not the selected program's current frame");
        }

        private static void Start(Coordinator owner, Options options)
        {
            var watch = Stopwatch.StartNew();
            owner.Start(options);
            var t = owner.State().Space;
            Expect(t.IsLive && t.Valid && t.IsAgent == options.UseAgent && t.Engine == (options.Engine ?? "win32"), "Identity or engine changed");
            Console.WriteLine("Started {0} ({1}) in {2} ms", options.Engine ?? options.Program, t.ExecutionIdentity, watch.ElapsedMilliseconds);
        }

        private static void PreviewOverlap(Coordinator owner, Client client, Workspace space)
        {
            int handled = 0;
            for (int n = 0; n < 3; n++)
            {
                using (var started = new ManualResetEventSlim())
                {
                    var previous = space.LastFrame;
                    var preview = Task.Run(() => owner.Local(space, task =>
                    {
                        started.Set();
                        task.Capture();
                    }, null, true));
                    try
                    {
                        Expect(started.Wait(3000), "Missing preview");
                        var reply = client.Raw("inspect_controls", new { workspace_id = space.Id, offset = 0 });
                        if (Equals(Wire.Field(reply, "isError"), true)) Denied(reply, "busy");
                        else
                        {
                            var scan = Wire.Decode((string)((Map)((object[])reply["content"])[0])["text"]);
                            Expect(((string)scan["text"]).Contains("全部书目 · 3 本"), "Wrong page after preview");
                            handled++;
                        }
                    }
                    finally { preview.GetAwaiter().GetResult(); }
                    Expect(space.LastFrame != null && space.LastFrame != previous && owner.State().Rights == Rights.Read,
                        "Local observation must not grant or deliver a frame");
                }
            }
            Console.WriteLine("{0}: {1}/3 read-only MCP inspections completed during refresh without retry", space.Engine, handled);
            Expect(handled == 3, "Local preview interrupted an authorized request");
        }

        private static void FormTask(Workspace task, Client client, string evidence)
        {
            string id=task.Id;
            var initial=Scan(client,id);
            Expect(!((object[])initial["controls"]).Cast<Map>().Any(m=>Equals(m["name"],"保留书签")),
                "Collapsed choices exposed");
            var settings=Find(initial,"invoke","阅读偏好");
            Expect(Equals(((object[])initial["controls"]).Cast<Map>().Single(m=>Equals(m["name"],"阅读偏好"))["value"],"false"),
                "Expected a collapsed preference panel");
            int confirmations=0;
            try
            {
                task.Act(settings,"invoke","",delegate{confirmations++;return false;});
                throw new InvalidOperationException("Browser ignored last-moment denial");
            }
            catch (LiveFailure failed) { if (failed.Code!="expired") throw; }
            Expect(confirmations==1 && ((string)Scan(client,id)["text"]).Contains("仅使用虚构资料"),"Unexpected dispatch on denial");
            Func<string,string> press=delegate(string name)
            {
                var page=Scan(client,id);
                string target=Find(page,"invoke",name);
                client.Tool("invoke_control",new{workspace_id=id,control_id=target});
                Denied(client.Raw("invoke_control",new{workspace_id=id,control_id=target}),"inspect_required");
                return (string)Scan(client,id)["text"];
            };
            Expect(press("阅读偏好").Contains("晨读 · 纸本 · 不留书签 · 未置顶"),"Expansion failed");
            Expect(press("阅读时段 · 夜读").Contains("夜读 · 纸本"),"Selecting an option failed");
            Expect(press("电子版").Contains("夜读 · 电子版"),"Radio failed");
            Expect(press("保留书签").Contains("电子版 · 保留书签"),"Checkbox failed");
            Expect(press("置顶").Contains("夜读 · 电子版 · 保留书签 · 已置顶"),"Toggle failed");
            var items=((object[])Scan(client,id)["controls"]).Cast<Map>().ToArray();
            foreach(var name in new[]{"阅读偏好","阅读时段 · 夜读","电子版","保留书签","置顶"})
                Expect(Equals(items.Single(m=>Equals(m["name"],name))["value"],"true"),"Missing checked state");
            foreach(var name in new[]{"阅读时段 · 晨读","纸本"})
                Expect(Equals(items.Single(m=>Equals(m["name"],name))["value"],"false"),"Missing cleared state");
            File.WriteAllBytes(Path.Combine(evidence,task.Engine+"-form.png"),task.Capture().Png);
            client.Tool("set_control_text",new{workspace_id=id,control_id=Find(Scan(client,id),"set_text","阅读时段"),value="am"});
            Expect(((string)Scan(client,id)["text"]).Contains("晨读 · 电子版 · 保留书签 · 已置顶"),"Legacy select value failed");
            var revoked=Find(Scan(client,id),"invoke","置顶");
            client.Tool("revoke_permission",new{workspace_id=id,permission="interact"});
            Denied(client.Raw("invoke_control",new{workspace_id=id,control_id=revoked}),"not_granted");
            Expect(((string)Scan(client,id)["text"]).Contains("晨读 · 电子版 · 保留书签 · 已置顶"),"Shadow action survived revocation");
            Console.WriteLine("PASS {0} MCP form: last-moment denial, open Shadow DOM select and radio, slotted checkbox, nested ARIA toggle, legacy select and revoke",task.Engine);
        }

        private static void RunTask(Coordinator owner, Options options, string evidence)
        {
            var front = GetForegroundWindow();
            Start(owner, options);
            bool browser = options.Kind == SpaceKind.Browser, font = options.Program == ApplicationChannel.FontSample;
            bool map = options.Program == ApplicationChannel.CharacterMap;
            string mode = browser ? "browser" : "application";
            string trace = options.Engine ?? Path.GetFileNameWithoutExtension(options.Program);
            bool custom = trace == "FixtureControls";
            bool windowed = trace == BrowserEngines.WindowedFirefox;
#if WINDOWED_FIREFOX
            windowed |= trace == "firefox";
#endif
            if (browser && options.UseAgent && windowed)
                Console.WriteLine("Windowed Firefox on private station: required moz:headless=false, job PID and browser client >=640x400. Page pixels via BiDi.");
            var basic = Rights.Read | Rights.View | Rights.Stop;
            var full = basic | (font ? Rights.None : Rights.Interact) | (browser ? Rights.Navigate : Rights.None);
            var space = owner.State().Space;
            using (var client = new Client())
            {
                using (var watch = new UsageSample.ForegroundCheck(space))
                {
                    if (!options.UseAgent)
                    {
                        Denied(client.Raw("request_access", new { mode, purpose = "只测试独立账户", permissions = new[] {"read"},
                            duration_minutes = 2, require_agent = true }), "identity_mismatch");
                        Expect(owner.State().Code == null, "Agent-only request queued on a current account");
                    }
                    var request = client.Tool("request_access", new { mode, purpose = "只操作本次合成测试内容", permissions = Coordinator.Names(full),
                        duration_minutes = 2, require_agent = options.UseAgent, one_frame = false });
                    Expect(!request.ContainsKey("workspace_id") && client.ToolCount == 35, "Early grant or wrong client");
                    string code = (string)request["code"];
                    Denied(client.Raw("inspect_controls", new { workspace_id = "unknown", offset = 0 }), "awaiting_approval");
                    owner.Authorize(code, Rights.View, true);
                    var info = client.Tool("get_workspace_status", new { });
                    string id = (string)info["workspace_id"];
                    Expect(Equals(info["executionIdentity"], space.ExecutionIdentity) && Equals(info["engine"], space.Engine), "Missing identity");
                    var where = new { workspace_id = id };
                    Denied(client.Raw("inspect_controls", new { workspace_id = id, offset = 0 }), "not_granted");
                    Denied(client.Raw("invoke_control", new { workspace_id = id, control_id = Guid.NewGuid().ToString("N") }), "not_granted");
                    var start = Capture(owner, client, id);
                    if (custom) CheckMarker(start, 0x0e6e5e);
                    UsageSample.Snapshot(Console.Out, space);
                    File.WriteAllBytes(Path.Combine(evidence, trace + "-initial.png"), start);
                    Denied(client.Raw("capture_workspace", where), "not_granted");
                    owner.Authorize(code, Rights.Read, false);
                    if (browser) PreviewOverlap(owner, client, space);
                    var page = Scan(client, id);
                    if (custom) Expect(!Wire.Encode(page).Contains("MASKED-SYNTHETIC") &&
                        ((object[])page["controls"]).Cast<Map>().Count(c => Equals(c["action"], "set_text")) == 1,
                        "Masked field leaked into readable text or editable controls");
                    Denied(client.Raw("capture_workspace", where), "not_granted");
                    Denied(client.Raw("read_note", where), "not_granted");
                    if (font)
                    {
                        Expect(((string)page["title"]).IndexOf("Arial", StringComparison.OrdinalIgnoreCase) >= 0 &&
                            ((object[])page["controls"]).Length == 0, "Font viewer displayed an error or offered a system action");
                    }
                    else
                    {
                        string label = browser ? "查找" : map ? "选择" : "生成预览";
                        string value = browser ? "杭州" : "你好，轻境！";
                        string stale = Find(page, "set_text", "");
                        var old = new { workspace_id = id, control_id = stale, value };
                        Denied(client.Raw("set_control_text", old), "not_granted");
                        bool blocked = false;
                        try { owner.Authorize(code, Rights.Interact, false); }
                        catch (InvalidOperationException) { blocked = true; }
                        Expect(blocked, "Interaction granted without read");
                        owner.Authorize(code, full, false);
                        Denied(client.Raw("set_control_text", old), "inspect_required");
                        var listed = Find(Scan(client, id), "set_text", "");
                        client.Tool("revoke_permission", new { workspace_id = id, permission = "interact" });
                        Expect((owner.State().Rights & (Rights.Read | Rights.Interact)) == Rights.Read, "Dropping interaction lost read");
                        Denied(client.Raw("set_control_text", new { workspace_id = id, control_id = listed, value }), "not_granted");
                        Expect(Find(Scan(client,id), "set_text", "") != listed, "Changed grants preserved old control IDs");
                        owner.Authorize(code, full, false);
                        page = Scan(client, id);
                        Denied(client.Raw("set_control_text", old), "stale");
                        page = Scan(client, id);
                        owner.Pause(true);
                        Denied(client.Raw("invoke_control", new { workspace_id = id, control_id = Find(page, "invoke", label) }), "paused");
                        owner.Pause(false);
                        Denied(client.Raw("invoke_control", new { workspace_id = id, control_id = Find(page, "invoke", label) }), "inspect_required");
                        page = Scan(client, id);
                        var edit = new { workspace_id = id, control_id = Find(page, "set_text", ""), value };
                        client.Tool("set_control_text", edit);
                        Denied(client.Raw("set_control_text", edit), "inspect_required");
                        Expect(space.LastFrame == null, "Stale preview after writing");
                        page = Scan(client, id);
                        Expect(((object[])page["controls"]).Cast<Map>().Any(c => Equals(c["value"], value)), "Text did not reach the control");
                        var button = new { workspace_id = id, control_id = Find(page, "invoke", label) };
                        client.Tool("invoke_control", button);
                        var final = Scan(client, id);
                        string output = (string)final["text"];
                        Expect(browser ? output.Contains("「杭州」的结果 · 1 本") && !output.Contains("茶馆的午后") :
                            map ? output.Contains("!") && output.Contains(value) : output.Contains("「" + value + "」"), "Button had no effect");
                        if (browser)
                        {
                            Expect(output.Replace("\r","").Contains("杭州\n西湖边的手记"),"Book rows lost their layout");
                            Expect((int)client.Tool("list_pages", where)["current"] == 1, "Page accounting");
                            Denied(client.Raw("open_page", new { workspace_id = id, page = 2 }), "scope");
                        }
                        Thread.Sleep(1050); // Production view limit.
                        var changed = Capture(owner, client, id);
                        if (custom)
                        {
                            CheckMarker(changed, 0xa04a24);
                            client.Tool("invoke_control", new {workspace_id = id, control_id = Find(Scan(client,id), "invoke", "窗口更新")});
                            Expect(Equals(Scan(client,id)["title"], "轻境更新样本"), "Alternate frame not requested");
                            Thread.Sleep(1050);
                            var alternate = client.Raw("capture_workspace", where);
                            if (Equals(Wire.Field(alternate,"isError"),true))
                            {
                                Denied(alternate,"pixels");
                                Console.WriteLine("PASS WM_PRINT ignored: refused output");
                            }
                            else
                            {
                                var outputPart = (Map)((object[])alternate["content"])[1];
                                var fresh = Convert.FromBase64String((string)outputPart["data"]);
                                File.WriteAllBytes(Path.Combine(evidence, "FixtureControls-alternate.png"),fresh);
                                CheckMarker(fresh,0x315797);
                                Console.WriteLine("PASS WM_PRINT ignored: returned current blue frame, no stale pixels");
                            }
                            client.Tool("invoke_control", new {workspace_id = id, control_id = Find(Scan(client,id), "invoke", "跳过绘制")});
                            Expect(Equals(Scan(client,id)["title"], "轻境空白样本"), "Blank fixture state did not apply");
                            Thread.Sleep(1050);
                            Denied(client.Raw("capture_workspace", where), "pixels");
                            Expect(space.LastFrame == null, "Returned old preview after an unpainted frame");
                            Console.WriteLine("PASS custom GUI: two exact marker colors, masked control omitted, empty print rejected");
                        }
                        File.WriteAllBytes(Path.Combine(evidence, trace + "-updated.png"), changed);
                        Expect(!start.SequenceEqual(changed), "Pixels did not change");
                        var stillValid = new { workspace_id = id, control_id = custom ? button.control_id : Find(Scan(client, id), "invoke", label) };
                        client.Tool("revoke_permission", new { workspace_id = id, permission = "read" });
                        Expect((owner.State().Rights & (Rights.Read | Rights.Interact)) == 0, "Dependent interaction not revoked");
                        Denied(client.Raw("invoke_control", stillValid), "not_granted");
                        owner.Authorize(code, full, false);
                        Denied(client.Raw("invoke_control", stillValid), "inspect_required");
                        if (browser)
                        {
                            client.Tool("open_page", new { workspace_id = id, page = 1 });
                            var initial = space.Capture();
                            client.Tool("scroll_page", new { workspace_id = id, percent = 0 });
                            Expect(space.LastFrame == initial, "No-op scrolling cleared the preview");
                            client.Tool("scroll_page", new { workspace_id = id, percent = 100 });
                            var first = client.Tool("read_page", new { workspace_id = id, offset = 0 });
                            Expect(((string)first["text"]).Contains("全部书目 · 3 本"), "Browser reload failed");
                            FormTask(space,client,evidence);
                        }
                    }
                    owner.Authorize(code, basic, false);
                }
                var status = client.Tool("get_workspace_status", new { });
                client.Tool("stop_workspace", new { workspace_id = (string)status["workspace_id"] });
                Expect(owner.State().Space == null && !owner.State().CleanupFailed && !space.Valid, "Stop not confirmed");
                Expect(!String.Join(" ", owner.History()).Contains("你好，轻境！"), "Logged user input");
            }
            Console.WriteLine("PASS {0}: {1}, real MCP, permission boundaries and stop. Foreground endpoint same: {2}", trace,
                font ? "read-only Arial image" : "set, invoke, read back, changed pixels, stale IDs and revoke", GetForegroundWindow() == front);
        }

        private static void Validation()
        {
            var id = Guid.NewGuid().ToString("N");
            Expect(!Operation.Valid("set_control_text", new Map { {"workspace_id",id}, {"control_id",id}, {"value",new string('X',2001)} }) &&
                !Operation.Valid("invoke_control", new Map { {"workspace_id",id}, {"control_id","1"} }) &&
                !Operation.Valid("inspect_controls", new Map { {"workspace_id",id}, {"offset",0}, {"path","sample.exe"} }), "Unsafe input accepted");
            foreach (string key in new[] { "execute", "run_program", "send_keys", "mouse_move", "eval", "browser_eval", "open_url" })
                Expect(!Operation.Valid(key, new Map()), "Unsafe tool " + key);
            foreach (string kind in new[] {"browser","application","reader","note","files","window"})
            {
                var proposal = new Map { {"purpose","控件权限测试"}, {"mode",kind}, {"duration_minutes",1},
                    {"permissions", new object[] {"interact"}} };
                Expect(!Operation.Valid("request_access", proposal), "Interaction requested without read");
                proposal["permissions"] = new object[] { "read", "interact" };
                Expect(Operation.Valid("request_access", proposal) == (kind == "browser" || kind == "application"),
                    "Unexpected interaction mode");
            }
            using (var route = new SiteRoute(new[] { "https://example.org/docs" }, null))
            {
                string host;
                Expect(route.AllowedTarget("CONNECT example.org:443 HTTP/1.1", out host), "Missing authorized domain");
                foreach (string sample in new[] { "CONNECT example.org.evil:443 HTTP/1.1", "CONNECT example.org:444 HTTP/1.1",
                    "CONNECT 127.0.0.1:443 HTTP/1.1", "GET https://example.org/ HTTP/1.1", "CONNECT other.example.org:443 HTTP/1.1" })
                    Expect(!route.AllowedTarget(sample, out host), "Proxy accepted unapproved target");
                foreach (string address in new[] { "http://example.org", "https://localhost", "file:///C:/", "javascript:void(0)", "https://a@example.org" })
                    Expect(!route.Permitted(address), "Scheme or hostname accepted");
                route.Bind((a,b) => false);
                using (var foreign = new TcpClient())
                {
                    foreign.Connect(IPAddress.Loopback, route.Port);
                    foreign.ReceiveTimeout = 2500;
                    bool refused = false;
                    try { refused = foreign.GetStream().ReadByte() < 0; }
                    catch (IOException) { refused = true; }
                    Expect(refused, "Relay answered a foreign process");
                }
            }
            foreach (var data in new[] { new Options {Kind = SpaceKind.Application, UseAgent = true, Program = ApplicationChannel.Demo, Engine = "chrome"},
                new Options {Kind = SpaceKind.Browser, UseAgent = true, Engine = "chrome"}, Web("not-a-browser"),
                new Options {Kind = SpaceKind.Browser, UseAgent = false, Engine = BrowserEngines.WindowedFirefox},
                new Options {Kind = SpaceKind.Browser, UseAgent = false, Engine = "chromium_shell"},
                new Options {Kind = SpaceKind.Browser, UseAgent = false, Engine = "firefox"} })
            {
                bool denied = false;
                try { using (new Workspace(data)) { } }
                catch (LiveFailure) { denied = true; }
                Expect(denied, "Identity or backend fallback");
            }
            Console.WriteLine("PASS application, identity, schema, domain, port and foreign-client refusals");
        }

        private static void Docs(Coordinator owner, string engine, bool proxy)
        {
            var options = Web(engine);
            options.Pages = new[] { "https://learn.microsoft.com/en-us/windows/win32/winstation/desktops",
                "https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects" };
            options.ShareLocalProxy = proxy;
            Start(owner, options);
            var t = owner.State().Space;
            try
            {
                var one = t.Inspect(0);
                Expect(Equals(one["site"], "learn.microsoft.com") && ((string)one["title"]).Contains("Desktops"), "Wrong web page");
                var image = t.Capture().Png;
                // Only this public documentation link, on the selected host.
                const string article = "Desktop Security and Access Rights";
                var link = ((object[])one["controls"]).Cast<Map>().FirstOrDefault(c =>
                    Equals(c["role"], "link") && Equals(c["name"], article) && Equals(c["value"], "learn.microsoft.com"));
                Expect(link != null, "Expected documentation link absent");
                t.Act((string)link["control_id"], "invoke", "");
                bool linked = false;
                var limit = Stopwatch.StartNew();
                while (limit.ElapsedMilliseconds < 13000 && t.Valid)
                {
                    Thread.Sleep(250);
                    var page = t.Inspect(0);
                    if (Equals(page["site"], "learn.microsoft.com") && ((string)page["title"]).Contains(article) &&
                        ((string)page["text"]).Contains(article)) { linked = true; break; }
                }
                Expect(linked && !t.Capture().Png.SequenceEqual(image), "The selected documentation link did not load");
                Console.WriteLine("PASS {0} opened the authorized documentation link and verified its article and viewport", engine);
                t.ShowPage(2);
                var two = t.Inspect(0);
                Expect(Equals(two["site"], "learn.microsoft.com") && ((string)two["title"]).Contains("Job Object") &&
                    !t.Capture().Png.SequenceEqual(image), "No live destination change");
                Expect(t.Scroll(75) && t.Position >= 55, "No scrolling");
                Console.WriteLine("PASS online {0}, Microsoft Learn, {1} + {2} characters, changed viewport and scroll", engine,
                    ((string)one["text"]).Length, ((string)two["text"]).Length);
            }
            finally { owner.Stop("结束在线测试"); }
        }

        internal static int Run(bool agent, bool docs, bool proxy, bool browsersOnly=false, bool shellOnly=false, bool windowedOnly=false)
        {
            if (shellOnly || windowedOnly) PermissionTests.BrowserRoutes();
            Validation();
            string evidence = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Live-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(evidence);
            Console.WriteLine("Evidence: " + evidence);
            using (var owner = new Coordinator())
            using (var server = new AccessServer(owner))
            {
                Expect(SpinWait.SpinUntil(() => server.Available, 3000), "MCP unavailable");
                if (!agent && !docs && !browsersOnly)
                    foreach (string name in new[] { ApplicationChannel.Demo, ApplicationChannel.CharacterMap, ApplicationChannel.FontSample,
                        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FixtureControls.exe") })
                        RunTask(owner, new Options {Kind = SpaceKind.Application, Program = name}, evidence);
                foreach (string engine in windowedOnly ? new[] { BrowserEngines.WindowedFirefox } : shellOnly ? new[] {"chromium_shell"} : agent ? new[] {"firefox"} : new[] {"edge","chrome"})
                {
                    try
                    {
                        if (engine == "chrome" && !File.Exists(EdgeProcess.ChromeExecutable)) throw new FileNotFoundException();
                        if (BrowserEngines.Firefox(engine) && !File.Exists(FirefoxTransport.Installed)) throw new FileNotFoundException();
                    }
                    catch (Exception error)
                    {
                        if (!(error is FileNotFoundException) && !(error is LiveFailure)) throw;
                        Console.WriteLine("SKIP " + engine + " not installed");
                        continue;
                    }
                    if (docs) Docs(owner, engine, proxy);
                    else
                    {
                        try { RunTask(owner, Web(engine), evidence); }
                        catch (LiveFailure ex) { Console.WriteLine("Browser failure: "+ex.Code); throw; }
#if LIGHTSPACE_BROWSER_CHECKS
                        Console.WriteLine("PASS private duplicate DOM and shadow buttons, overlays, stale frames, document changes, offscreen controls and form regressions");
#endif
                        if (!agent) WebSurface.CheckControls(engine);
                    }
                }
            }
            return 0;
        }
    }
}
