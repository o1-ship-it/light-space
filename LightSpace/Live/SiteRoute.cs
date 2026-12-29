using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LightSpace
{
    // Per-task HTTPS CONNECT relay, never a general system proxy. It carries TLS bytes
    // without decrypting them. No third party proxy credentials, headers or certificates.
    // A domain is granted as a whole, including the page's own scripts and form actions.
    internal sealed class SiteRoute : IDisposable
    {
        private readonly IPEndPoint upstream;
        private readonly HashSet<string> hosts;
        private readonly HashSet<string> tunnelHosts;
        internal readonly bool PublicHttps;
        private readonly object gate = new object();
        private readonly List<TcpClient> sockets = new List<TcpClient>();
        private readonly TcpListener listener;
        private volatile bool stopped;
        private readonly Task server;
        private volatile Func<int, int, bool> owned;
        internal readonly int Port;
        internal readonly Uri[] Sites;
        internal bool Valid { get { return !stopped && !server.IsCompleted; } }

        internal SiteRoute(string[] pages, IPEndPoint approved, bool verification = false, bool publicHttps = false)
        {
            if (pages == null || pages.Length > 8 || approved != null &&
                (pages.Length == 0 || approved.Port <= 0 || !approved.Address.Equals(IPAddress.Loopback) &&
                !approved.Address.Equals(IPAddress.IPv6Loopback))) throw new LiveFailure("scope");
            Sites = Array.ConvertAll(pages, BrowserTask.Validate);
            PublicHttps = publicHttps;
            if (publicHttps && (Sites.Length!=1 || !PublicName(Sites[0].IdnHost))) throw new LiveFailure("scope");
            hosts = new HashSet<string>(Sites.Select(site => site.IdnHost), StringComparer.OrdinalIgnoreCase);
            // Supplemental TLS tunnels never become readable pages or selectable start URLs.
            tunnelHosts = new HashSet<string>(hosts, StringComparer.OrdinalIgnoreCase);
            if (verification)
                foreach (string url in VerificationScope.Endpoints(pages))
                    tunnelHosts.Add(BrowserTask.Validate(url).IdnHost);
            upstream = approved;
            listener = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
            try
            {
                listener.Start(16);
                Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                if (approved != null && Port == approved.Port) throw new LiveFailure("scope");
                server = Task.Run((Func<Task>)Listen);
            }
            catch { listener.Stop(); throw; }
        }

        internal void Bind(Func<int, int, bool> owns)
        {
            if (owned != null || owns == null) throw new InvalidOperationException();
            owned = owns;
        }

        // DNS names only. Check resolved IPs on every connection as well.
        internal static bool PublicName(string host)
        {
            if (String.IsNullOrEmpty(host) || host.Length>253 || !host.Contains(".") ||
                host.Any(c => c>127 || !Char.IsLetterOrDigit(c) && c!='.' && c!='-')) return false;
            var labels=host.Split('.');
            if (labels.Any(s=>s.Length<1 || s.Length>63 || s[0]=='-' || s[s.Length-1]=='-') ||
                !Char.IsLetter(labels.Last()[0])) return false;
            try
            {
                var uri=BrowserTask.Validate("https://"+host+"/");
                return String.Equals(uri.IdnHost,host,StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException) { return false; }
        }

        internal bool Permitted(string value)
        {
            if (String.IsNullOrEmpty(value) || stopped) return false;
            try
            {
                var host=BrowserTask.Validate(value).IdnHost;
                return PublicHttps ? PublicName(host) : hosts.Contains(host);
            }
            catch (ArgumentException) { return false; }
        }

        internal bool AllowedTarget(string firstLine, out string site)
        {
            site = null;
            if (stopped || firstLine == null || !firstLine.StartsWith("CONNECT ", StringComparison.Ordinal) ||
                !firstLine.EndsWith(":443 HTTP/1.1", StringComparison.Ordinal) || firstLine.Length < 25) return false;
            var host = firstLine.Substring(8, firstLine.Length - 8 - ":443 HTTP/1.1".Length);
            if (PublicHttps ? !PublicName(host) : !tunnelHosts.Contains(host) ||
                host.Any(c => c > 127 || !Char.IsLetterOrDigit(c) && c != '.' && c != '-')) return false;
            site = host;
            return true;
        }

        private async Task Listen()
        {
            try
            {
                while (!stopped)
                {
                    var request = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    if (!Track(request)) continue;
                    Serve(request);
                }
            }
            catch (ObjectDisposedException) { }
            catch (SocketException) { }
        }

        private bool Track(TcpClient socket)
        {
            lock (gate)
            {
                if (stopped || sockets.Count >= 72) { socket.Close(); return false; }
                sockets.Add(socket);
                return true;
            }
        }

        private void Done(TcpClient socket)
        {
            if (socket == null) return;
            lock (gate) { sockets.Remove(socket); }
            socket.Close();
        }

        private static async Task<string> FirstLine(NetworkStream stream)
        {
            // No read-ahead beyond the HTTP header. TLS starts directly after it.
            var data = new byte[8192];
            for (int i = 0; i < data.Length; i++)
            {
                if (await stream.ReadAsync(data, i, 1).ConfigureAwait(false) != 1) throw new IOException();
                if (i > 2 && data[i] == 10 && data[i - 1] == 13 && data[i - 2] == 10 && data[i - 3] == 13)
                {
                    int newline = Array.IndexOf(data, (byte)13);
                    if (newline < 0 || newline > 512 || data.Take(newline).Any(c => c < 32 || c > 126)) throw new IOException();
                    return Encoding.ASCII.GetString(data, 0, newline);
                }
            }
            throw new IOException();
        }

        private static Task Write(NetworkStream stream, string value)
        {
            var bytes = Encoding.ASCII.GetBytes(value);
            return stream.WriteAsync(bytes, 0, bytes.Length);
        }

        // Report only an actual denial for the chosen host. No speculative DNS
        // on typing, automatic proxy selection, or fallback to another route.
        private readonly HashSet<string> syntheticDenied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal void BeginVisit(string host)
        {
            lock (gate) syntheticDenied.Remove(host);
        }

        internal bool NeedsProxy(string host)
        {
            lock (gate) return syntheticDenied.Contains(host);
        }

        internal void CheckAddresses(string domain, IPAddress[] addresses)
        {
            if (addresses.Length==0 || addresses.Any(ip=>!BrowserTask.PublicAddress(ip) && !BrowserTask.SyntheticRoute(ip)))
                throw new LiveFailure("scope");
            if (upstream==null && addresses.Any(BrowserTask.SyntheticRoute))
            {
                lock (gate) if (hosts.Contains(domain)) syntheticDenied.Add(domain);
                throw new LiveFailure("proxy_required");
            }
        }

        private async Task<TcpClient> Connect(string domain)
        {
            var addresses = await Dns.GetHostAddressesAsync(domain).ConfigureAwait(false);
            // Only a human-approved upstream may handle synthetic proxy DNS results.
            CheckAddresses(domain,addresses);
            var routes = upstream == null ? addresses.OrderBy(ip => ip.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
                .Take(4).Select(ip => new IPEndPoint(ip, 443)).ToArray() : new[] { upstream };
            foreach (var endpoint in routes)
            {
                var remote = new TcpClient(endpoint.AddressFamily);
                if (!Track(remote)) throw new IOException();
                try
                {
                    // Connect to the verified IP directly, with no second DNS lookup.
                    using (var timeout = new Timer(delegate { remote.Close(); }, null, 5500, Timeout.Infinite))
                    {
                        await remote.ConnectAsync(endpoint.Address, endpoint.Port).ConfigureAwait(false);
                        if (!endpoint.Equals(remote.Client.RemoteEndPoint)) throw new IOException();
                        if (upstream != null)
                        {
                            var stream = remote.GetStream();
                            await Write(stream, "CONNECT " + domain + ":443 HTTP/1.1\r\nHost: " + domain + ":443\r\n\r\n").ConfigureAwait(false);
                            var line = await FirstLine(stream).ConfigureAwait(false);
                            if (!line.StartsWith("HTTP/1.1 200 ", StringComparison.Ordinal) &&
                                !line.StartsWith("HTTP/1.0 200 ", StringComparison.Ordinal)) throw new IOException();
                        }
                    }
                    return remote;
                }
                catch { Done(remote); if (stopped) throw; }
            }
            throw new IOException();
        }

        private static async Task Pump(Stream from, Stream to)
        {
            try { await from.CopyToAsync(to, 32768).ConfigureAwait(false); }
            catch (Exception) { } // Either end can shut down the pair.
        }

        private async void Serve(TcpClient request)
        {
            TcpClient remote = null;
            try
            {
                var check = owned;
                var peer = (IPEndPoint)request.Client.RemoteEndPoint;
                if (check == null || !peer.Address.Equals(IPAddress.Loopback) || !check(peer.Port, Port)) return;
                var source = request.GetStream();
                using (var timeout = new Timer(delegate { request.Close(); }, null, 14000, Timeout.Infinite))
                {
                    string host;
                    if (!AllowedTarget(await FirstLine(source).ConfigureAwait(false), out host))
                    {
                        await Write(source, "HTTP/1.1 403 Forbidden\r\nConnection: close\r\nContent-Length: 0\r\n\r\n").ConfigureAwait(false);
                        return;
                    }
                    remote = await Connect(host).ConfigureAwait(false);
                    await Write(source, "HTTP/1.1 200 Connection Established\r\n\r\n").ConfigureAwait(false);
                }
                var tunnel = remote.GetStream();
                await Task.WhenAny(Pump(source, tunnel), Pump(tunnel, source)).ConfigureAwait(false);
            }
            catch (Exception) { } // Deny on timeout, identity, resolver or route errors. No fallback.
            finally { Done(remote); Done(request); }
        }

        public void Dispose()
        {
            if (stopped) return;
            stopped = true;
            listener.Stop();
            lock (gate)
            {
                foreach (var item in sockets) item.Close();
                sockets.Clear();
            }
        }
    }
}
