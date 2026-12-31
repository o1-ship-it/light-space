using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;

namespace LightSpace
{
    // Local suggestions never grant access. A connector may propose an origin and
    // engine, but it cannot supply a proxy, read preferences or open a browser.
    internal sealed class BrowserOffer
    {
        internal readonly string Engine, Site, Port;
        internal bool Verification { get { return !BrowserEngines.Independent(Engine) && VerificationScope.Supports(new[]{Site}); } }
        internal string Name { get { return BrowserEngines.Description(Engine); } }
        internal string Route { get { return Port==null ? "直连" : "代理 127.0.0.1:"+Port; } }
        private BrowserOffer(string engine,string site,string port)
        {
            Engine=engine; Site=site; Port=port;
        }

        internal static bool Listening(int port)
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(p=>
                p.Port==port && (p.Address.Equals(IPAddress.Loopback) || p.Address.Equals(IPAddress.Any)));
        }

        internal static string SuggestedPort(string local,string inherited,string exclusions,Func<int,bool> listening)
        {
            if (!String.IsNullOrWhiteSpace(exclusions)) return null;
            try
            {
                if (!String.IsNullOrWhiteSpace(inherited))
                {
                    var p=BrowserTask.EnvironmentRoute(inherited,exclusions).GetProxy(new Uri("https://example.org/"));
                    if (p.Host!="127.0.0.1") return null;
                    local=p.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                if (String.IsNullOrEmpty(local)) return null;
                BrowserTask.TaskRoute(local,exclusions);
                return listening(Int32.Parse(local,System.Globalization.CultureInfo.InvariantCulture)) ? local : null;
            }
            catch (Exception) { return null; }
        }

        private static string[] Local()
        {
            try
            {
                if (AppLibrary.Temporary) return null;
                var file=new FileInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"browser.local.txt"));
                if (!file.Exists || file.Length>1024 || (file.Attributes & FileAttributes.ReparsePoint)!=0) return null;
                string[] lines=File.ReadAllLines(file.FullName,Encoding.UTF8);
                if (lines.Length==1) return new[]{null,null,lines[0]};
                if (lines.Length!=3 || (lines[0]!="edge" && lines[0]!="chrome") || !Operation.ValidSite(lines[1])) return null;
                var uri=BrowserTask.Validate(lines[1]);
                if (uri.AbsolutePath!="/" || uri.IdnHost.Length>80) return null;
                return lines;
            }
            catch (Exception) { return null; }
        }

        private static string PortFor(string[] pref)
        {
            return SuggestedPort(pref==null ? null : pref[2], Environment.GetEnvironmentVariable("HTTPS_PROXY"),
                Environment.GetEnvironmentVariable("NO_PROXY"),Listening);
        }
        internal static string LocalPort() { return PortFor(Local()); }

        internal static BrowserOffer From(Proposal request)
        {
            if (request==null || request.Mode!="browser") return null;
            if (request.ExecutionMode=="independent" && request.AllowsIdentity(true) &&
                request.StartUrl!=null && (request.BrowserEngine==null || BrowserEngines.ExplicitIndependent(request.BrowserEngine)))
            {
                try { BrowserTask.Validate(request.StartUrl); } catch (ArgumentException) { return null; }
                return new BrowserOffer(request.BrowserEngine??"firefox",request.StartUrl,LocalPort());
            }
            if (request.ExecutionMode!="current_user" || !request.AllowsIdentity(false)) return null;
            var pref=Local();
            if (request.BrowserEngine==null && (pref==null || pref[0]==null)) return null;
            string site=request.StartUrl ?? pref[1];
            string engine=request.BrowserEngine ?? pref[0];
            if (!Operation.ValidSite(site) || (engine!="edge" && engine!="chrome")) return null;
            try { BrowserTask.Validate(site); } catch (ArgumentException) { return null; }
            return new BrowserOffer(engine,site,PortFor(pref));
        }

        internal Options Launch(Proposal request)
        {
            bool agent=BrowserEngines.Independent(Engine);
            if (request==null || request.Mode!="browser" || !request.AllowsIdentity(agent) ||
                request.ExecutionMode!=(agent?"independent":"current_user") ||
                (agent ? (request.BrowserEngine??"firefox")!=Engine || request.StartUrl!=Site :
                 request.BrowserEngine!=null && (request.BrowserEngine!=Engine || request.StartUrl!=Site)))
                throw new InvalidOperationException("申请已经变化，请重新核对。");
            if (Port!=null && Port!=LocalPort())
                throw new InvalidOperationException("本机代理已变化，未启动。请重新核对。");
            return new Options {Kind=SpaceKind.Browser,UseAgent=agent,Engine=Engine,Minutes=request.Minutes,
                Pages=new[]{Site},PublicHttps=request.PublicHttps,ShareLocalProxy=Port!=null,BrowserProxyPort=Port};
        }
    }
}
