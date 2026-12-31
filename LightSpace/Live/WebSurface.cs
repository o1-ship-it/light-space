using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // Both engines execute the same fixed functions in a separate script realm.
    // No client expression, script, selector, debug command, coordinate or keystroke.
    internal sealed partial class WebSurface : ILiveSurface
    {
        private readonly SiteRoute route;
        private readonly FirefoxTransport firefox;
        private readonly BrowserProtocol chromium;
        private readonly string context;
        private readonly string[] hosts;
        private readonly string demo;
        private readonly Dictionary<string, Target> ids = new Dictionary<string, Target>();
        private int disposed;
        private string loaded;
        private sealed class Target
        {
            internal string Key,Action;
            internal Document Page;
            internal bool Outside;
        }
        // Keep these only in the isolated worker. A host name and even a URL
        // can remain unchanged while a completely different document loads.
        private sealed class Document
        {
            internal string Url,Context,Generation;
            internal readonly string ScanId=Guid.NewGuid().ToString("N");
        }

        public bool Valid { get { return Volatile.Read(ref disposed) == 0 && route.Valid &&
            (firefox != null ? firefox.Valid : chromium != null && chromium.IsValid); } }

        internal WebSurface(string engine, string desktop, string[] pages, IPEndPoint upstream,
            CancellationToken startup = default(CancellationToken))
            : this(engine, desktop, pages, upstream, startup, false) { }

        internal WebSurface(string engine, string desktop, string[] pages, IPEndPoint upstream,
            CancellationToken startup, bool verification, bool publicHttps = false)
        {
            startup.ThrowIfCancellationRequested();
            bool shell = engine == "chromium_shell";
            if (BrowserEngines.Independent(engine) ? desktop == null : desktop != null || engine != "chrome" && engine != "edge")
                throw new LiveFailure("scope");
            if (verification && desktop != null) throw new LiveFailure("scope");
            // A cross-site task can reach the known challenge from any start host.
            LocalVerification = desktop==null && (verification || publicHttps);
            route = new SiteRoute(pages, upstream, verification, publicHttps);
            hosts = route.Sites.Select(u => u.IdnHost).Distinct().ToArray();
            demo = "data:text/html;charset=utf-8," + Uri.EscapeDataString(Demo);
            try
            {
                if (desktop != null) PrivateStation.VerifyCurrent(desktop);
                if (BrowserEngines.Firefox(engine))
                {
                    var profile = Path.Combine(Path.GetTempPath(), "Firefox-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(profile);
                    File.WriteAllText(Path.Combine(profile, "user.js"), FirefoxPreferences(route.Port), Wire.Utf8);
                    firefox = new FirefoxTransport(desktop, profile, AllowedRequest, engine == BrowserEngines.WindowedFirefox);
                    route.Bind((a,b) => firefox.Owns(a,b,false));
                    var tab = FirefoxTab();
                    context = (string)tab["context"];
                    firefox.Command("browsingContext.setViewport", new { context, viewport = new { width = 1152, height = 800 }, devicePixelRatio = 1 });
                    firefox.Command("browser.setDownloadBehavior", new { downloadBehavior = new { type = "denied" } });
                    firefox.Command("session.subscribe", new { events = new[] { "network.beforeRequestSent" } });
                    firefox.Command("network.addIntercept", new { phases = new[] { "beforeRequestSent" } });
                }
                else
                {
                    chromium = new BrowserProtocol(startup, shell || engine == "chrome", route.Port, desktop);
                    route.Bind((a,b) => FirefoxTransport.VerifySocket(a, b, chromium.Owns));
                }
                startup.ThrowIfCancellationRequested();
                using (startup.Register(route.Dispose)) Open(0);
                startup.ThrowIfCancellationRequested();
                if (desktop!=null && hosts.Length==0 && loaded==demo) CheckPrivateDemo();
            }
            catch { Dispose(); throw; }
        }

        private static string FirefoxPreferences(int port)
        {
            // Only in the disposable profile. Use the browser's normal sandbox, CSP and TLS verifier.
            var prefs = new Map {
                // This task uses one tab. Don't prewarm spare content processes
                // for future tabs. Keep Firefox's normal site isolation.
                {"dom.ipc.processPrelaunch.enabled",false},
                {"browser.shell.checkDefaultBrowser",false},{"browser.startup.page",0},{"browser.startup.homepage","about:blank"},
                {"browser.startup.firstrunSkipsHomepage",true},{"network.proxy.type",1},
                {"network.proxy.http","127.0.0.1"},{"network.proxy.http_port",port},
                {"network.proxy.ssl","127.0.0.1"},{"network.proxy.ssl_port",port},
                {"network.proxy.no_proxies_on",""},{"network.trr.mode",5},{"network.dns.disablePrefetch",true},
                {"network.prefetch-next",false},{"network.predictor.enabled",false},{"network.http.speculative-parallel-limit",0},
                {"network.http.http3.enable",false},{"network.captive-portal-service.enabled",false},{"network.connectivity-service.enabled",false},
                {"media.peerconnection.enabled",false},{"media.navigator.enabled",false},{"media.volume_scale","0.0"},
                {"geo.enabled",false},{"dom.webnotifications.enabled",false},{"dom.push.enabled",false},
                {"permissions.default.camera",2},{"permissions.default.microphone",2},{"permissions.default.geo",2},
                {"browser.formfill.enable",false},{"signon.rememberSignons",false},{"signon.autofillForms",false},
                {"app.normandy.enabled",false},{"datareporting.policy.dataSubmissionEnabled",false},{"toolkit.telemetry.enabled",false},
                {"browser.tabs.warnOnClose",false},{"browser.newtabpage.enabled",false},{"browser.tabs.loadDivertedInBackground",false},
                {"browser.link.open_newwindow",1},{"browser.link.open_newwindow.restriction",0}
            };
            return String.Join("\n", prefs.Select(p => "user_pref(" + Wire.Encode(p.Key) + "," + Wire.Encode(p.Value) + ");")) + "\n";
        }

        private bool AllowedRequest(string url)
        {
            return url == "about:blank" || url == demo && hosts.Length == 0 ||
                url.StartsWith("data:image/", StringComparison.Ordinal) || route.Permitted(url);
        }

        private Map FirefoxTab()
        {
            var items = (object[])firefox.Command("browsingContext.getTree", new { maxDepth = route.PublicHttps ? 12 : 0 })["contexts"];
            foreach (Map item in items)
                if (context == null || Equals(item["context"], context))
                {
                    if (route.PublicHttps && FirefoxChallenge(item))
                        throw new LiveFailure("verification_unavailable");
                    return item;
                }
            throw new LiveFailure("browser");
        }

        private static bool FirefoxChallenge(Map frame)
        {
            if (VerificationScope.IsChallenge(Wire.Field(frame,"url") as string)) return true;
            var children=Wire.Field(frame,"children") as object[];
            return children!=null && children.Cast<Map>().Any(FirefoxChallenge);
        }

        private Map ChromeFrame()
        {
            return (Map)((Map)chromium.Call("Page.getFrameTree", new { })["frameTree"])["frame"];
        }

        private static bool ContainsVerification(Map tree)
        {
            var children=Wire.Field(tree,"childFrames") as object[];
            if (children==null) return false;
            foreach (Map child in children)
            {
                var frame=(Map)child["frame"];
                if (VerificationScope.IsChallenge(Wire.Field(frame,"url") as string) ||
                    ContainsVerification(child)) return true;
            }
            return false;
        }

        private string CheckLocation(Document page=null)
        {
            if (!Valid || loaded == null) throw new LiveFailure("navigation");
            Map data;
            if (LocalVerification || chromium!=null && route.PublicHttps)
            {
                var tree=(Map)chromium.Call("Page.getFrameTree", new { })["frameTree"];
                if (ContainsVerification(tree)) throw new LiveFailure(ChallengeFailure(LocalVerification,route.PublicHttps,true,false));
                data=(Map)tree["frame"];
            }
            else data = firefox == null ? ChromeFrame() : FirefoxTab();
            string url = data["url"] as string;
            var failed = Wire.Field(data, "unreachableUrl") as string;
            if (failed != null) throw new LiveFailure(FailedNavigation(failed));
            if (VerificationScope.IsChallenge(url))
                throw new LiveFailure(ChallengeFailure(LocalVerification,route.PublicHttps,false,false));
            bool offline=hosts.Length==0 && url==demo;
            if (!offline && !route.Permitted(url)) throw new LiveFailure("scope");
            if (page!=null)
            {
                page.Url=url;
                if (firefox!=null)
                {
                    // The default window realm survives same-document edits,
                    // but not a reload. Ignore our own isolated script realm.
                    page.Context=context;
                    var result=firefox.Command("script.getRealms",new { context, type="window" });
                    foreach (Map window in AgentProtocol.Items(Wire.Field(result,"realms"),64))
                    {
                        if (!Equals(Wire.Field(window,"context"),context) ||
                            !Equals(Wire.Field(window,"type"),"window") || Wire.Field(window,"sandbox")!=null) continue;
                        if (page.Generation!=null) throw new LiveFailure("stale");
                        page.Generation=AgentProtocol.Text(Wire.Field(window,"realm"),512);
                    }
                }
                else
                {
                    page.Context=Wire.Field(data,"id") as string;
                    page.Generation=Wire.Field(data,"loaderId") as string;
                }
                if (String.IsNullOrEmpty(page.Generation) || String.IsNullOrEmpty(page.Context))
                    throw new LiveFailure("stale");
            }
            return offline ? "离线实验页" : new Uri(url).IdnHost;
        }

        private void SameDocument(Document original)
        {
            var current=new Document();
            try
            {
                CheckLocation(current);
                if (current.Url!=original.Url || current.Context!=original.Context ||
                    current.Generation!=original.Generation) throw new LiveFailure("stale");
            }
            catch { ids.Clear(); throw; }
        }

        public void Open(int index,Func<bool> confirm=null)
        {
            if (index < 0 || index >= Math.Max(1, route.Sites.Length)) throw new LiveFailure("scope");
            var url = hosts.Length == 0 ? demo : route.Sites[index].AbsoluteUri;
            if (confirm!=null && !confirm()) throw new LiveFailure("expired");
            ids.Clear();
            loaded = null;
            string host=hosts.Length==0 ? null : route.Sites[index].IdnHost;
            if (host!=null) route.BeginVisit(host);
            try { NavigateTo(url); }
            catch (LiveFailure)
            {
                if (host!=null && route.NeedsProxy(host)) throw new LiveFailure("proxy_required");
                throw;
            }
        }

        private void NavigateTo(string url)
        {
            if (firefox != null)
                firefox.Command("browsingContext.navigate", new { context, url, wait = "interactive" }, 14500);
            else
            {
                var response = chromium.Call("Page.navigate", new { url });
                if (Wire.Field(response, "errorText") != null || Equals(Wire.Field(response, "isDownload"), true))
                    throw new LiveFailure("navigation");
                string loader = Wire.Field(response, "loaderId") as string;
                var sw = Stopwatch.StartNew();
                for (;;)
                {
                    var f = ChromeFrame();
                    if ((loader == null || Equals(Wire.Field(f, "loaderId"), loader)) &&
                        !Equals(f["url"], "about:blank") && chromium.Evaluate("document.readyState") != "loading") break;
                    if (sw.ElapsedMilliseconds > 9000) throw new LiveFailure("navigation");
                    Thread.Sleep(50);
                }
            }
            loaded = url;
            try { CheckLocation(); }
            catch { loaded = null; throw; }
        }

        // Pass opaque strings in the protocol's argument array, never splice them into a script.
        private string Script(string function, params string[] args)
        {
            return CallScript(null,function,args);
        }

        // Creating an isolated world or checking the location can take time.
        // Ask the manager again at the last boundary before dispatching an edit.
        private string CallScript(Func<bool> confirm, string function, params string[] args)
        {
            Map result;
            if (firefox != null)
            {
                var payload = new { functionDeclaration = function, target = new { context, sandbox = "LightSpace" },
                    awaitPromise = true, arguments = Array.ConvertAll(args, arg => new { type = "string", value = arg }) };
                if (confirm != null && !confirm()) throw new LiveFailure("expired");
                var data = firefox.Command("script.callFunction", payload);
                if (!Equals(data["type"], "success")) throw new LiveFailure("result");
                result = (Map)data["result"];
            }
            else
            {
                var frame = ChromeFrame();
                var world = chromium.Call("Page.createIsolatedWorld", new { frameId = (string)frame["id"], worldName = "LightSpace" });
                if (confirm != null && !confirm()) throw new LiveFailure("expired");
                var data = chromium.Call("Runtime.callFunctionOn", new {
                    functionDeclaration = function, executionContextId = world["executionContextId"],
                    returnByValue = true, awaitPromise = true, arguments = Array.ConvertAll(args, arg => new { value = arg })
                });
                if (data.ContainsKey("exceptionDetails")) throw new LiveFailure("result");
                result = (Map)data["result"];
            }
            if (!Equals(Wire.Field(result, "type"), "string")) throw new LiveFailure("result");
            return AgentProtocol.Text(Wire.Field(result, "value"), 256000);
        }

        internal void CloseNetwork() { route.Dispose(); }
        private string LinkScope { get { return route.PublicHttps ? "null" : Wire.Encode(hosts); } }

        public Map Inspect(int offset)
        {
            ids.Clear();
            var page=new Document();
            var host=CheckLocation(page);
            var result=Wire.Decode(Script(Scan,LinkScope,offset.ToString(System.Globalization.CultureInfo.InvariantCulture),page.ScanId));
            if (result == null || result.ContainsKey("error")) throw new LiveFailure("result");
            SameDocument(page);
            result["site"] = host;
            foreach (Map item in AgentProtocol.Items(result["controls"], LiveCommon.MaxControls))
            {
                var id = Guid.NewGuid().ToString("N");
                ids.Add(id,new Target { Key=(string)item["key"], Action=(string)item["action"], Page=page,
                    Outside=Equals(Wire.Field(item,"requires_scroll"),true) });
                item.Remove("key");
                item["control_id"] = id;
            }
            return result;
        }

        public void Act(string id, string action, string text)
        {
            Act(id,action,text,()=>true);
        }

        internal void Act(string id, string action, string text, Func<bool> confirm)
        {
            Target target;
            if (!ids.TryGetValue(id, out target) || target.Action != action) throw new LiveFailure("stale");
            LiveCommon.CheckText(text);
            ids.Clear();
            SameDocument(target.Page);
            if (target.Outside) throw new LiveFailure("requires_scroll");
            if (confirm == null) throw new LiveFailure("expired");
            string state = CallScript(confirm, Apply, target.Key, action, text, LinkScope, target.Page.ScanId);
            if (state != "ok") throw new LiveFailure(state == "scope" ? "scope" : state == "stale" ? "stale" : "result");
        }

        public int Scroll(int percent,Func<bool> confirm=null)
        {
            if (percent < 0 || percent > 100) throw new LiveFailure("scope");
            var page=new Document();
            CheckLocation(page);
            ids.Clear();
            if (Script(PrepareScroll,page.ScanId)!="ready") throw new LiveFailure("stale");
            SameDocument(page);
            var position=CallScript(delegate {
                if (confirm!=null && !confirm()) return false;
                SameDocument(page);
                return true;
            },ScrollFn,percent.ToString(System.Globalization.CultureInfo.InvariantCulture),page.ScanId);
            SameDocument(page);
            if (position=="stale") throw new LiveFailure("stale");
            return Int32.Parse(position,System.Globalization.CultureInfo.InvariantCulture);
        }

        // Partial methods are absent from normal builds. The dedicated
        // offline checks link a fixed fixture into the test agent only.
        partial void CheckPrivateDemo();
        partial void CheckNavigationRace();

        public Bitmap Capture() { return Capture(null); }

        internal Bitmap Capture(Action authorize)
        {
            var page=new Document();
            CheckLocation(page);
            CheckNavigationRace();
            if (authorize!=null) authorize();
            Map result = firefox != null
                ? firefox.Command("browsingContext.captureScreenshot", new { context, origin = "viewport" })
                : chromium.Call("Page.captureScreenshot", new { format = "png", fromSurface = true });
            SameDocument(page);
            var bytes = AgentProtocol.Bytes(result["data"], 6 * 1024 * 1024);
            using (var input = new MemoryStream(bytes))
            using (var image = new Bitmap(input))
            {
                if (image.Size != new Size(1152, 800)) throw new LiveFailure("pixels");
                return new Bitmap(image);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            try { route.Dispose(); }
            finally
            {
                if (firefox != null) firefox.Dispose();
                if (chromium != null) chromium.Dispose();
            }
        }
    }
}
