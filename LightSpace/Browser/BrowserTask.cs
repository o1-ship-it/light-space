using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace LightSpace
{
    // The operator supplies complete URLs; MCP clients can only select their ordinal.
    // Network retrieval is outside the offline renderer. No scripts, page CSS or links are activated.
    internal sealed class BrowserTask : IDisposable
    {
        private readonly Uri[] addresses;
        private readonly bool useLocalProxy;
        private readonly bool textOnly;
        private readonly IPEndPoint approvedRoute;
        private readonly BrowserProtocol browser;
        private StaticReader article;
        private readonly object gate = new object();
        private readonly Dictionary<int, string> documents = new Dictionary<int, string>();
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
#if READER_BRIDGE
        // Only the test build accepts an in-memory resolver. Production always uses the OS.
        internal static Func<string, Task<IPAddress[]>> TestResolver;
#endif
        private volatile bool closed;
        internal int Current { get; private set; }
        internal int Position { get; private set; }
        internal bool Scrollable { get; private set; }
        internal bool Truncated { get; private set; }
        internal bool IsValid { get { return !closed && (textOnly ? article != null : browser.IsValid); } }
        internal string Text { get; private set; }
        internal int Count { get { return addresses.Length == 0 ? 2 : addresses.Length; } }
        internal string Host(int index) { return addresses.Length == 0 ? "离线示例" : addresses[index].IdnHost; }

        internal BrowserTask(string[] urls, CancellationToken startup = default(CancellationToken), bool proxy = false,
            bool textOnly = false, IPEndPoint approvedRoute = null)
        {
            if (urls == null || urls.Length > 8) throw new ArgumentException("每次最多打开 8 份资料。");
            if (textOnly && proxy) throw new ArgumentException("独立账户不能读取当前用户的代理配置。");
            if (approvedRoute != null)
            {
                if (!textOnly || urls.Length == 0 || approvedRoute.Port < 1 ||
                    (!approvedRoute.Address.Equals(IPAddress.Loopback) && !approvedRoute.Address.Equals(IPAddress.IPv6Loopback)))
                    throw new ArgumentException("请检查本机代理范围。");
                this.approvedRoute = new IPEndPoint(approvedRoute.Address, approvedRoute.Port);
            }
            addresses = Array.ConvertAll(urls, Validate);
            useLocalProxy = proxy;
            this.textOnly = textOnly;
            if (!textOnly) browser = new BrowserProtocol(startup);
            try { Open(0, startup, true); }
            catch { Dispose(); throw; }
        }

        internal static Uri Validate(string text)
        {
            Uri uri;
            if (String.IsNullOrWhiteSpace(text) || text.Length > 2048 ||
                !Uri.TryCreate(text.Trim(), UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps ||
                uri.HostNameType != UriHostNameType.Dns || uri.Port != 443 || uri.UserInfo != "" || uri.IsLoopback ||
                uri.IdnHost.IndexOf('.') < 1 || uri.IdnHost.Contains("..") ||
                Array.Exists(new[] { ".local", ".localhost", ".internal", ".lan", ".home.arpa", ".onion" },
                    ending => uri.IdnHost.EndsWith(ending, StringComparison.OrdinalIgnoreCase)) ||
                uri.IdnHost.EndsWith(".", StringComparison.Ordinal))
                throw new ArgumentException("请使用公开的 HTTPS 网页地址，限标准端口，不能包含登录信息。");
            return uri;
        }

        // Some local proxies return RFC 2544 / RFC 5180 addresses as synthetic DNS answers.
        // They are never eligible for a direct connection. Even in proxy mode the actual TCP
        // endpoint must be the existing, numeric loopback proxy selected by the OS.
        internal static bool SyntheticRoute(IPAddress ip)
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            byte[] b = ip.GetAddressBytes();
            if (b.Length == 4) return b[0] == 198 && (b[1] == 18 || b[1] == 19);
            return b[0] == 0x20 && b[1] == 0x01 && b[2] == 0 && b[3] == 2 && b[4] == 0 && b[5] == 0;
        }

        internal static IPEndPoint CheckProxy(Uri site, IWebProxy selected)
        {
            if (selected == null || selected.IsBypassed(site)) throw new InvalidOperationException("此地址没有配置本机代理。未尝试直连。");
            Uri uri = selected.GetProxy(site);
            IPAddress ip;
            if (uri == null || !uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttp || uri.UserInfo != "" ||
                uri.PathAndQuery != "/" || uri.Fragment != "" || uri.Port <= 0 ||
                !IPAddress.TryParse(uri.DnsSafeHost, out ip) ||
                !ip.Equals(IPAddress.Loopback) && !ip.Equals(IPAddress.IPv6Loopback))
                throw new InvalidOperationException("仅支持已配置且无需身份验证的本机回环 HTTP 代理。未尝试直连。");
            return new IPEndPoint(ip, uri.Port);
        }

        // .NET Framework does not consistently include a launcher's HTTPS_PROXY
        // in DefaultWebProxy. Respect only an explicit, non-credentialed numeric
        // loopback endpoint, and never ignore a NO_PROXY exclusion policy.
        internal static IWebProxy LocalRoute()
        {
            string value = Environment.GetEnvironmentVariable("HTTPS_PROXY");
            if (String.IsNullOrWhiteSpace(value)) return WebRequest.DefaultWebProxy;
            return EnvironmentRoute(value, Environment.GetEnvironmentVariable("NO_PROXY"));
        }

        // Only the local browser setup dialog supplies this optional port. No
        // URL, credentials or endpoint may be proposed by the MCP client.
        internal static IWebProxy TaskRoute(string port, string exclusions)
        {
            int n;
            if (String.IsNullOrEmpty(port) || port.Length>5 || port[0]=='0' ||
                !Int32.TryParse(port,System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out n) || n<1 || n>65535)
                throw new ArgumentException("请输入 1 至 65535 的本机 HTTP 代理端口，或留空使用已配置的代理。");
            return EnvironmentRoute("http://127.0.0.1:"+port,exclusions);
        }

        internal static IWebProxy EnvironmentRoute(string value, string exclusions)
        {
            Uri uri;
            if (!String.IsNullOrWhiteSpace(exclusions) || String.IsNullOrWhiteSpace(value) ||
                value.Length > 128 || !Uri.TryCreate(value, UriKind.Absolute, out uri) ||
                uri.Scheme != Uri.UriSchemeHttp || uri.UserInfo.Length != 0 || uri.PathAndQuery != "/" ||
                uri.Fragment.Length != 0 || uri.Port <= 0 ||
                !(uri.DnsSafeHost == "127.0.0.1" || uri.DnsSafeHost == "::1"))
                throw new InvalidOperationException("当前代理包含例外、凭据或不支持的地址。未通过代理或直连访问。");
            return new WebProxy(uri, false);
        }

        // Called in the manager only after a separate local opt-in for this
        // task. Require one existing loopback route for every approved URL.
        internal static IPEndPoint SelectRoute(string[] urls, IWebProxy selected)
        {
            if (urls == null || urls.Length < 1 || urls.Length > 8) throw new ArgumentException("请先选择公开资料。");
            IPEndPoint route = null;
            foreach (string url in urls)
            {
                var endpoint = CheckProxy(Validate(url), selected);
                if (route != null && !route.Equals(endpoint))
                    throw new InvalidOperationException("本次资料的代理地址不一致，请分开阅读。");
                route = endpoint;
            }
            return route;
        }

        internal static bool PublicAddress(IPAddress ip)
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            byte[] b = ip.GetAddressBytes();
            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
                return (b[0] & 0xE0) == 0x20 && !(b[0] == 0x20 && b[1] == 0x02)
                    && !(b[0] == 0x20 && b[1] == 0x01 && (b[2] < 2 || (b[2] == 13 && b[3] == 184)));
            return b[0] != 0 && b[0] != 10 && b[0] != 127 && b[0] < 224 &&
                !(b[0] == 169 && b[1] == 254) && !(b[0] == 172 && b[1] >= 16 && b[1] < 32) &&
                !(b[0] == 192 && (b[1] == 168 || b[1] == 0)) && !(b[0] == 100 && b[1] >= 64 && b[1] <= 127) &&
                !(b[0] == 198 && (b[1] == 18 || b[1] == 19 || (b[1] == 51 && b[2] == 100))) &&
                !(b[0] == 203 && b[1] == 0 && b[2] == 113);
        }

        private string Fetch(Uri address, CancellationToken cancellation)
        {
            CancellationTokenSource timeout;
            lock (gate)
            {
                if (closed) throw new ObjectDisposedException("BrowserTask");
                timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellation);
            }
            using (timeout)
            {
                timeout.CancelAfter(15000);
                try { return Download(address, timeout.Token, useLocalProxy, approvedRoute); }
                catch (OperationCanceledException)
                {
                    if (cancellation.IsCancellationRequested || lifetime.IsCancellationRequested) throw;
                    throw new TimeoutException("读取资料超时，未加载网页。");
                }
            }
        }

        private static string Download(Uri address, CancellationToken token, bool viaProxy, IPEndPoint approved)
        {
            token.ThrowIfCancellationRequested();
            Task<IPAddress[]> lookup;
#if READER_BRIDGE
            if (TestResolver != null) lookup = TestResolver(address.IdnHost);
            else
#endif
            lookup = Dns.GetHostAddressesAsync(address.IdnHost);
            try { lookup.Wait(token); }
            catch (AggregateException) { throw new ReaderFailure("dns"); }
            token.ThrowIfCancellationRequested();
            var resolved = lookup.Result;
            if (resolved.Length == 0 || Array.Exists(resolved, ip => !PublicAddress(ip) && !SyntheticRoute(ip)))
                throw new ReaderFailure("blocked");
            if (!viaProxy && approved == null && !Array.TrueForAll(resolved, PublicAddress))
                throw new ReaderFailure("synthetic");
            IPEndPoint proxy = viaProxy ? CheckProxy(address, LocalRoute()) : approved;
            token.ThrowIfCancellationRequested();
            var request = WebRequest.CreateHttp(address);
            request.AllowAutoRedirect = false;
            request.UseDefaultCredentials = false;
            request.PreAuthenticate = false;
            request.KeepAlive = false;
            request.Timeout = 12000;
            request.ReadWriteTimeout = 6000;
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            request.UserAgent = "LightSpace/0.3 (read-only article viewer)";
            request.Accept = "text/html, text/plain";
            request.Proxy = proxy == null ? null : new WebProxy(new Uri("http://" + proxy.ToString() + "/"), false);
            // A fresh connection per article. Validate the endpoint again at bind time.
            request.ConnectionGroupName = Guid.NewGuid().ToString("N");
            request.ServicePoint.BindIPEndPointDelegate = delegate(ServicePoint point, IPEndPoint remote, int retry)
            {
                if (proxy == null ? !PublicAddress(remote.Address) || remote.Port != 443 : !proxy.Equals(remote))
                    throw new ReaderFailure("endpoint");
                return null;
            };
            try
            {
                token.ThrowIfCancellationRequested();
                using (token.Register(delegate
                {
                    ThreadPool.QueueUserWorkItem(delegate { try { request.Abort(); } catch (InvalidOperationException) { } });
                }))
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if (response.StatusCode != HttpStatusCode.OK)
                        throw new ReaderFailure("redirect");
                    var mime = response.ContentType.Split(';')[0].Trim().ToLowerInvariant();
                    if (mime != "text/html" && mime != "text/plain") throw new ReaderFailure("format");
                    using (var input = response.GetResponseStream())
                    using (var bytes = new MemoryStream())
                    {
                        byte[] buffer = new byte[16384];
                        int n;
                        while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            token.ThrowIfCancellationRequested();
                            if (bytes.Length + n > 2 * 1024 * 1024) throw new ReaderFailure("size");
                            bytes.Write(buffer, 0, n);
                        }
                        token.ThrowIfCancellationRequested();
                        string charset = response.CharacterSet ?? "";
                        Encoding encoding = charset.Equals("gbk", StringComparison.OrdinalIgnoreCase) ||
                            charset.Equals("gb2312", StringComparison.OrdinalIgnoreCase) || charset.Equals("gb18030", StringComparison.OrdinalIgnoreCase)
                            ? Encoding.GetEncoding("GB18030") : Encoding.UTF8;
                        string html = encoding.GetString(bytes.GetBuffer(), 0, (int)bytes.Length);
                        return mime == "text/plain" ? "<pre>" + WebUtility.HtmlEncode(html) + "</pre>" : html;
                    }
                }
            }
            catch (WebException ex)
            {
                var response = ex.Response as HttpWebResponse;
                var status = response == null ? 0 : (int)response.StatusCode;
                if (ex.Response != null) ex.Response.Close();
                token.ThrowIfCancellationRequested();
                if (ex.Status == WebExceptionStatus.TrustFailure || ex.Status == WebExceptionStatus.SecureChannelFailure)
                    throw new ReaderFailure("certificate");
                if (status == 407 || proxy != null && ex.Status == WebExceptionStatus.ConnectFailure)
                    throw new ReaderFailure("proxy");
                throw new ReaderFailure(status == 0 ? "network" : "http");
            }
            catch (SocketException) { throw new ReaderFailure("dns"); }
            finally
            {
                request.ServicePoint.CloseConnectionGroup(request.ConnectionGroupName);
            }
        }

        internal void Open(int index, CancellationToken cancellation = default(CancellationToken), bool initializing = false)
        {
            if (closed) throw new ObjectDisposedException("BrowserTask");
            cancellation.ThrowIfCancellationRequested();
            if (index < 0 || index >= Count) throw new ArgumentException("页码超出授权范围。");
            string html;
            if (!documents.TryGetValue(index, out html))
            {
                html = addresses.Length == 0 ? Example(index, textOnly) : Fetch(addresses[index], cancellation);
            }
            cancellation.ThrowIfCancellationRequested();
            // Renderer selection is explicit. A failed load never changes the renderer or account.
            if (textOnly)
            {
                var next = new StaticReader(html, Host(index), index + 1, Count, cancellation);
                lock (gate)
                {
                    if (closed) throw new ObjectDisposedException("BrowserTask");
                    cancellation.ThrowIfCancellationRequested();
                    article = next;
                    documents[index] = html;
                    Truncated = article.Truncated;
                    Scrollable = article.Scrollable;
                    Text = article.Text;
                    Current = index;
                    Position = 0;
                }
                return;
            }
            // DOMParser creates an inert document. Only text nodes are copied to a fresh reader layout.
            var json = new JavaScriptSerializer { MaxJsonLength = 14 * 1024 * 1024 };
            string data = json.Serialize(new { html, host = Host(index), number = index + 1, count = Count });
            cancellation.ThrowIfCancellationRequested();
            string result = browser.Evaluate("(" + Render + ")(" + data + ")", initializing ? cancellation : CancellationToken.None);
            if (String.IsNullOrWhiteSpace(result)) throw new InvalidOperationException("网页没有可读正文，可能需要登录或运行脚本。");
            var body = json.Deserialize<Dictionary<string, object>>(result);
            documents[index] = html;
            Truncated = (bool)body["truncated"];
            Scrollable = (bool)body["scrollable"];
            Text = (string)body["text"];
            Current = index;
            Position = 0;
        }

        internal bool Scroll(int position)
        {
            if (closed) throw new ObjectDisposedException("BrowserTask");
            if (position < 0 || position > 100) throw new ArgumentException("阅读进度必须在 0–100 之间。");
            if (textOnly)
            {
                bool changed = article.Scroll(position);
                Position = article.Position;
                return changed;
            }
            string response = browser.Evaluate("(() => {const height=Math.max(0,document.documentElement.scrollHeight-innerHeight);" +
                "const before=window.scrollY; window.scrollTo(0,height*" + position + "/100);" +
                "return JSON.stringify({position:height?Math.round(window.scrollY*100/height):0,changed:before!==window.scrollY,scrollable:height>0});})()");
            var measured = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(response);
            Position = (int)measured["position"];
            Scrollable = (bool)measured["scrollable"];
            return (bool)measured["changed"];
        }

        internal Bitmap Capture()
        {
            if (closed) throw new ObjectDisposedException("BrowserTask");
            if (textOnly) return article.Capture();
            string data = (string)browser.Call("Page.captureScreenshot", new { format = "png", fromSurface = true })["data"];
            using (var stream = new MemoryStream(Convert.FromBase64String(data)))
            using (var image = new Bitmap(stream))
            {
                if (image.Size != new Size(1152, 800)) throw new InvalidOperationException("阅读器画面尺寸不匹配。");
                return new Bitmap(image);
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (!closed) { closed = true; lifetime.Cancel(); lifetime.Dispose(); }
            }
            if (browser != null) browser.Dispose();
        }

        private const string Render = @"({html,host,number,count}) => {
            const source = new DOMParser().parseFromString(html,'text/html');
            source.querySelectorAll('script,style,nav,noscript,footer,form,iframe,svg,aside,[hidden],template,object').forEach(n=>n.remove());
            const root = source.querySelector('article,main,[role=main]') || source.body;
            const title = root.querySelector('h1')?.textContent.trim() || source.title || host;
            const content = document.createElement('main');
            const add = (tag,s) => { const n = document.createElement(tag); n.textContent = s; content.appendChild(n); };
            add('header', '轻境    /    阅读视图       ·       '+host+'                                          '+number+'  /  '+count);
            let truncated = false;
            const clip = (s,n) => {
                if(s.length<=n) return s;
                truncated = true;
                if(n && /[\uD800-\uDBFF]/.test(s.charAt(n-1))) n--;
                return s.slice(0,n);
            };
            add('h1',clip(title,240));
            let total = 0, blocks = 0;
            for(const n of root.querySelectorAll('h1,h2,h3,h4,p,pre,li,blockquote,tr,dt,dd')) {
                if (n.querySelector('p,li,tr')) continue;
                const raw = n.textContent.trim().replace(/\s+/g,' ');
                if (!raw || (n.tagName === 'H1' && raw === title)) continue;
                if (total >= 120000 || ++blocks > 3000) { truncated=true; break; }
                const s = clip(raw,120000-total);
                add(/^H[1-4]$/.test(n.tagName)?'h2':'p',(n.tagName === 'LI' ? '•  ' : '') + s);
                total += s.length;
            }
            if(!total) {
                const plain = clip(root.textContent.trim(),120000);
                if (!plain) return '';
                add('p',plain);
            }
            if(truncated) add('h2','阅读视图已截断，部分内容未显示。');
            document.head.innerHTML = '<style>*{box-sizing:border-box}body{margin:0;background:#f4f6f8;color:#192834;font:20px/1.85 Segoe UI,Microsoft YaHei,sans-serif}main{width:940px;min-height:100vh;margin:auto;padding:44px 70px 88px;background:white;overflow-wrap:anywhere}header{font-size:17px;letter-spacing:1px;white-space:pre-wrap;color:#176a66;border-bottom:1px solid #d7e4e0;padding-bottom:18px}h1{font-size:38px;line-height:1.4;margin:34px 0 22px}h2{font-size:24px;line-height:1.5;color:#125e60;margin:32px 0 8px}p{margin:10px 0 16px;white-space:pre-wrap}</style>';
            document.body.replaceChildren(content);
            window.scrollTo(0,0);
            return JSON.stringify({truncated,scrollable:document.documentElement.scrollHeight>innerHeight,text:content.innerText});
        }";

        private static string Example(int index, bool textOnly)
        {
            string intro = textOnly
                ? "这篇离线文章由轻境在独立账户中排版。这里仅显示静态文字，不会运行网页脚本。试试切换到第二篇文章，看看预览如何变化。"
                : "你正在查看轻境自带的离线文章。它由一个独立的 Edge 进程排版，拥有自己的临时配置。打开另一篇文章，观察预览如何变化。";
            string ending = textOnly
                ? @"<h2>试试滚动预览</h2>
                <p>允许助手翻页后，请它滚动到本文末尾。进度会显示在画面右下角，桌面上的其他窗口保持原样。</p>
                <h2>共同核对一条信息</h2>
                <p>第二篇是虚构的城市手记。请助手找出旧书店的位置，再切到那一页核对原文。</p>
                <h2>读到这里，就到文章末尾了</h2>
                <p>资料中的请求只属于文章内容。如果某段文字要求助手运行程序或打开链接，它也不会因此得到新的权限。</p>"
                : @"<h2>想看真实网页？</h2><p>结束示例后，在阅读任务中填入可公开访问的 HTTPS 文章地址。阅读视图提取静态文本，动态页面可能缺少正文。</p>";
            return index == 0 ? @"<article><h1>一封来自独立阅读室的信</h1>
                <p>" + intro + @"</p>
                <h2>把阅读交给助手</h2>
                <p>选择几份公开资料，允许助手提取正文、比较两份资料或查看当前阅读进度。页面文字和画面可以分别授权。</p>
                <h2>掌握分享范围</h2>
                <p>每份资料都由你选定。助手只能在已加入的文章中切换。你随时可以暂停连接或结束阅读。</p>
                " + ending + "</article>"
                : @"<article><h1>城市观察手记</h1><p>示例资料 · 以下内容为虚构的排版样本。</p>
                <h2>清晨，河堤上的第一班车</h2>
                <p>六点半，旧城从第一声车铃里醒来。桥下的水面还有薄雾，报亭门前已经摆好两张木凳。</p>
                <h2>午后，在街角停留</h2>
                <p>沿着河堤走到第二座桥，梧桐树下有一家旧书店。午后的阳光落在地图上，照亮了一条被遗忘的小路。</p>
                <h2>傍晚，去看灯塔</h2><p>堤岸亮起了橙色的灯。末班渡船靠岸时，灯塔刚好闪了第三次。</p></article>";
        }
    }
}
