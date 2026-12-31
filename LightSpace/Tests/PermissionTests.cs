using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal static partial class PermissionTests
    {
        private static void Check(bool ok, string why) { if (!ok) throw new Exception(why); }

        private static T Field<T>(object obj, string name)
        {
            return (T)obj.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(obj);
        }

        private static string Text(Map value) { return (string)((Map)((object[])value["content"])[0])["text"]; }

        private static void Reject(Map value, string expected)
        {
            Check(Equals(Wire.Field(value, "isError"), true) && ((object[])value["content"]).Length == 1 &&
                Text(value).StartsWith(expected + " "), "Expected " + expected + " denial");
        }

        private static void Messages()
        {
            Check(NativeSurface.IsAuxiliaryWindow("UAC_InputIndicatorOverlayWnd") &&
                NativeSurface.IsAuxiliaryWindow("UAC Input Indicator") &&
                !NativeSurface.IsAuxiliaryWindow("Qt6QWindowPopupDropShadowSaveBits") &&
                !NativeSurface.IsAuxiliaryWindow("#32770"),"Application window filtering");
            foreach (var input in new[] { new byte[1], BitConverter.GetBytes(-1), BitConverter.GetBytes(Wire.MaxRequest + 1),
                new byte[] { 2,0,0,0,0 } })
            {
                bool refused = false;
                try { using (var stream = new MemoryStream(input)) Wire.Read(stream, Wire.MaxRequest); }
                catch (InvalidDataException) { refused = true; }
                catch (EndOfStreamException) { refused = true; }
                Check(refused, "Invalid frame accepted");
            }
            using (var client = new Client())
            {
                var expected = new[] { "request_access", "get_workspace_status", "list_workspaces", "list_authorized_resources",
                    "list_windows", "capture_window", "list_app_windows", "select_app_window", "app_pointer", "list_key_targets", "app_key", "list_app_commands", "invoke_app_command", "capture_app_overview", "capture_workspace", "read_note", "update_note", "list_files",
                    "read_file", "write_output", "list_pages", "open_page", "read_page", "scroll_page",
                    "inspect_controls", "press_app_control", "invoke_control", "set_control_text", "read_lab_input", "submit_program", "get_run_result",
                    "create_report", "pause_workspace", "revoke_permission", "stop_workspace" };
                var tools = (object[])client.Call("tools/list", new { })["tools"];
                Check(client.ToolCount == expected.Length && tools.Length == expected.Length &&
                    new HashSet<string>(tools.Cast<Map>().Select(tool => (string)tool["name"])).SetEquals(expected), "Unexpected tool catalog");
                Reject(client.Raw("request_access", new { }), "no_task");
                foreach (var sample in new[] { "create_workspace", "capture_screen", "read_note", "write_output", "open_page" })
                {
                    bool refused = false;
                    try { client.Raw(sample, new { path = "fixture.ignore", unknown = 1 }); }
                    catch (ArgumentException) { refused = true; }
                    Check(refused, "Unexpected tool or parameter accepted");
                }
                Check(Equals(client.Tool("get_workspace_status", new { })["state"], "disconnected"), "Invalid access connected");
            }
            Console.WriteLine("PASS: 35 named tools, framing, no task, no raw commands or unrecognized parameters");
        }

        private static void RevokeAtChangeDeadline()
        {
            long tick=0;
            using(var owner=new Coordinator(()=>Interlocked.Read(ref tick)))
            {
                owner.Start(new Options {Kind=SpaceKind.Files,Minutes=30,SampleFiles=true,AllowOutputs=true});
                var initial=Wire.Decode(Wire.Encode(new {mode="files",purpose="检查",duration_minutes=5,
                    permissions=new[]{"read"},require_agent=false}));
                var edit=Wire.Decode(Wire.Encode(new {mode="files",purpose="追加",duration_minutes=5,
                    workspace_id=owner.State().Space.Id,permissions=new[]{"read","write"},require_agent=false}));
                foreach(var order in new[]{"withdraw","timer","deadline","decline","late"})
                {
                    var c=new Connection();
                    owner.Invoke(c,"request_access",initial);
                    owner.Authorize(c.Code,Rights.Read,false);
                    Check(!(owner.Invoke(c,"request_access",edit) is ToolFailure),"Amendment refused");
                    lock(Field<object>(owner,"gate"))
                    {
                        Interlocked.Add(ref tick,order=="deadline" ? 300000 : order=="decline" ? 119999 : 120000);
                        if(order=="timer") owner.Invoke(c,"get_workspace_status",new Map());
                        if(order=="late" || order=="decline")
                        {
                            bool timedOut;
                            Check(owner.DeclineChange(c.Code,out timedOut) && timedOut==(order=="late") &&
                                c.ChangeResult==(order=="late" ? "expired" : "declined") &&
                                c.Approved && c.Rights==Rights.Read && c.Until==c.OriginalUntil,"Bad change decision");
                        }
                        string reason;
                        Check(owner.RevokeConnection(c.LocalId,out reason) && c.EndReason==reason &&
                            reason==(order=="deadline" ? "expired" : "revoked"),
                            "Wrong final reason for "+order);
                        Check(c.Released && !owner.CanDeliver(c) && c.Rights==Rights.None &&
                            !owner.DeclineChange(c.Code) && owner.State().Code==null,"Revoked grant revived");
                    }
                }
            }
            Console.WriteLine("PASS amendment deadline, both withdrawal orders, grant expiry, timely and late refusal");
        }

        private static void ColdApprovalTray()
        {
            int loops=0;
            ManagerForm.RunApprovalLoop(false,delegate { throw new Exception("Unexpected standby icon"); },
                delegate { throw new Exception("Unexpected tray failure"); },delegate { ++loops; });
            Check(loops==1,"Skipped the hidden approval loop");

            foreach (int failures in new[]{0,1,Int32.MaxValue})
            {
                int icons=0, alerts=0;
                loops=0;
                var log=new List<string>();
                Action show=delegate {
                    if (++icons<=failures) throw new System.ComponentModel.Win32Exception(5);
                };
                ManagerForm.RunApprovalLoop(true,show,log.Add,delegate { ++loops; });
                Check(loops==1 && icons==1 && log.Count==(failures==0 ? 0 : 1),"Standby icon blocked startup");

                long tick=0;
                using (var owner=new Coordinator(()=>Interlocked.Read(ref tick)))
                {
                    var peer=new Connection();
                    var ask=Wire.Decode(Wire.Encode(new {mode="application",prepare=true,purpose="核对样本",
                        require_agent=true,permissions=new[]{"read"},duration_minutes=3}));
                    Check(!(owner.Invoke(peer,"request_access",ask) is ToolFailure),"Cold request rejected");
                    var notice=new ManagerForm.ApprovalNotice();
                    Action<string,string> alert=delegate(string title,string body) {
                        Check(body.Contains(peer.Code),"Wrong cold notification");
                        ++alerts;
                    };
                    bool persistent=failures==Int32.MaxValue;
                    foreach (long at in new long[]{0,1999,2000,5999,6000,119999})
                    {
                        Interlocked.Exchange(ref tick,at);
                        var state=owner.State();
                        bool sent=notice.TrySend(state,at,show,alert,log.Add);
                        int expected=persistent && at>=6000 ? 4 : persistent && at>=2000 ? 3 : 2;
                        Check(sent==(!persistent && at==0) && icons==expected && alerts==(persistent ? 0 : 1),
                            "Cold retry budget or duplicate notification");
                        Check(!state.Approved && state.Space==null && state.Rights==Rights.None &&
                            state.Code==peer.Code && peer.Until==120000,"Tray changed approval or deadline");
                    }
                    Check(log.Count==(persistent ? 3 : failures) && log.All(line=>!line.Contains(peer.Code)),
                        "Missing, repeated or identifying tray failure record");
                    Interlocked.Exchange(ref tick,120000);
                    owner.Invoke(peer,"get_workspace_status",new Map());
                    Check(peer.Released && peer.EndReason=="expired" && !peer.Approved &&
                        peer.Rights==Rights.None && owner.State().Space==null,"Cold approval did not expire safely");
                }
            }
            Console.WriteLine("PASS simulated cold tray skip, first failure, persistent failure, bounded retries and expiry");
        }

        private static void NotificationAfterOpen()
        {
            bool visible=true;
            var noticeState=new ManagerForm.ApprovalNotice();
            int alerts=0;
            var s=new Snapshot {Code="FIRST",PairSeconds=120};
            Action show=delegate { visible=true; };
            Action<string,string> notice=delegate(string title,string text) {
                Check(visible && text.Contains(s.Code) && text.Contains(s.PairSeconds+" 秒") &&
                    title.Contains("追加")==s.Changing,"Wrong or invisible approval notification");
                ++alerts;
            };
            noticeState.TrySend(s,0,show,notice);
            visible=false; // User opens the initial request from the system tray.
            noticeState.TrySend(s,0,show,notice);
            s.Approved=true;
            s.Code="ROTATED";
            noticeState.TrySend(s,0,show,notice);
            Check(!visible && alerts==1,"Repeated an old or approved request");
            s.Code="NEXT";
            s.Approved=false;
            s.Changing=true;
            s.PairSeconds=105;
            noticeState.TrySend(s,0,show,notice);
            Check(visible && alerts==2,"No second prompt after first was opened");
            visible=false;
            noticeState.TrySend(s,0,show,notice);
            Check(!visible && alerts==2,"Reissued the same change");
            Console.WriteLine("PASS notification dispatch after opening initial request; simulated tray, no repeated prompt");
            var second=new ManagerForm.ApprovalNotice();
            int calls=0;
            Action fail=delegate { calls++; throw new System.ComponentModel.Win32Exception(); };
            Check(!second.TrySend(s,0,fail,notice) && !second.TrySend(s,1999,fail,notice) && calls==1,
                "Icon failure retried too soon");
            Check(!second.TrySend(s,2000,show,delegate {fail();}) && visible && calls==2,
                "Failed balloon hid the recovery icon");
            Check(!second.TrySend(s,5999,show,notice) && second.TrySend(s,6000,show,notice) &&
                !noticeState.TrySend(s,7000,show,notice) && alerts==3,"Paired retry or duplicate");
            s.Code="NEW";
            foreach(long tick in new long[]{0,2000,6000,12000,30000}) second.TrySend(s,tick,fail,notice);
            Check(calls==5,"Unbounded notification retries");
            s.Code="FRESH";
            Check(second.TrySend(s,0,show,notice) && alerts==4,"Old retry budget blocked new decision");
            Console.WriteLine("PASS independent notice state, icon failure, retained icon, bounded recovery and new request");
        }

        internal static int StatusAfterRelease()
        {
            BrowserRoutes();
            ModePolicy();
            ColdApprovalTray();
            NotificationAfterOpen();
            RevokeAtChangeDeadline();
            long tick=100;
            using(var owner=new Coordinator(()=>Interlocked.Read(ref tick)))
            using(var server=new AccessServer(owner))
            {
                Check(SpinWait.SpinUntil(()=>server.Available,3000),"Test pipe unavailable");
                using(var client=new Client())
                {
                    var ask=new {mode="application",prepare=true,app_name="模拟编辑器",
                        purpose="仅核对样本",require_agent=true,permissions=new[]{"read"},duration_minutes=5};
                    foreach(var reason in new[]{"declined","expired","revoked"})
                    {
                        bool grant=reason=="revoked";
                        if(grant) owner.Start(new Options {Kind=SpaceKind.Files,Minutes=5,SampleFiles=true});
                        var proposal=client.Tool("request_access",grant ? (object)new {} : ask);
                        string code=(string)proposal["code"];
                        if(grant) owner.Authorize(code,Rights.Read,false);
                        var delay=Task.Run(delegate {
                            Thread.Sleep(160);
                            if(reason=="expired") Interlocked.Add(ref tick,120001);
                            else Check(owner.Revoke(code),"Release failed");
                        });
                        if(grant) delay.Wait();
                        var status=client.Tool("get_workspace_status",grant ? (object)new {} : new {mode="application",wait_seconds=3});
                        delay.Wait();
                        Check(Equals(status["state"],"disconnected") && status.Count==2 &&
                            Equals(Wire.Field(status,"reason"),reason) && owner.State().Code==null,
                            "Unexpected terminal metadata for "+reason+": "+Wire.Encode(status));
                        Check(client.Tool("get_workspace_status",new {}).Count==1,"Replayed old terminal state");
                        if(grant) owner.Stop("仅测试状态");
                    }
                }
            }
            Console.WriteLine("PASS: real MCP pending decline, timer expiry, revoke, no data or replay");
            return 0;
        }

        internal static void BrowserRoutes()
        {
            Check(BrowserOffer.SuggestedPort("8888","http://127.0.0.1:7890",null,p=>p==7890)=="7890" &&
                BrowserOffer.SuggestedPort("8888",null,null,p=>p==8888)=="8888" &&
                BrowserOffer.SuggestedPort("8888",null,"*",p=>true)==null &&
                BrowserOffer.SuggestedPort("8888",null,null,p=>false)==null &&
                BrowserOffer.SuggestedPort("8888","http://example.org:80",null,p=>true)==null,"Proxy discovery boundary");
            var args=new Map {{"mode","browser"},{"execution_mode","current_user"},{"prepare",true},
                {"require_agent",false},{"permissions",new object[]{"read"}},{"duration_minutes",2},
                {"purpose","核对测试站点"},{"browser_engine","edge"},{"start_url","https://example.org/"}};
            Check(Operation.Valid("request_access",args),"Browser request denied");
            var proposal=new Proposal(args);
            var offer=BrowserOffer.From(proposal);
            Check(offer!=null && offer.Name=="Edge" && offer.Site=="https://example.org/","Wrong offer");
            var launch=offer.Launch(proposal);
            Check(proposal.MatchesBrowser(launch) && !launch.UseAgent && launch.Minutes==2,"Wrong launch");
            var across=new Map(args) {{"network_scope","public_https"}};
            var proposalAcross=new Proposal(across);
            var approved=BrowserOffer.From(proposalAcross).Launch(proposalAcross);
            Check(Operation.Valid("request_access",across) && approved.PublicHttps &&
                !proposal.Matches(proposalAcross) && !proposal.MatchesBrowser(approved) &&
                !proposalAcross.MatchesBrowser(launch) && proposalAcross.MatchesBrowser(approved),"Network scope binding");
            foreach(string key in new[]{"browser_engine","execution_mode","start_url","prepare","require_agent"})
            {
                var missing=new Map(across);
                missing.Remove(key);
                Check(!Operation.Valid("request_access",missing),"Scope without "+key);
            }
            var isolated=new Map(across);
            isolated.Remove("browser_engine");
            isolated["execution_mode"]="independent";
            isolated["require_agent"]=true;
            var agentRequest=new Proposal(isolated);
            var agentOffer=BrowserOffer.From(agentRequest);
            var agentStart=agentOffer.Launch(agentRequest);
            Check(Operation.Valid("request_access",isolated) && agentOffer.Name=="Firefox" &&
                agentStart.UseAgent && agentStart.Engine=="firefox" && agentStart.PublicHttps &&
                agentRequest.MatchesBrowser(agentStart) && !agentRequest.MatchesBrowser(approved) &&
                !proposalAcross.MatchesBrowser(agentStart),"Independent cross-site offer mismatch");
            var visible=new Map(isolated) {{"browser_engine",BrowserEngines.WindowedFirefox}};
            var windowRequest=new Proposal(visible);
            var windowOffer=BrowserOffer.From(windowRequest);
            var windowStart=windowOffer.Launch(windowRequest);
            Check(Operation.Valid("request_access",visible) && windowOffer.Name=="Firefox 窗口版" &&
                windowStart.UseAgent && windowStart.Engine==BrowserEngines.WindowedFirefox &&
                windowRequest.MatchesBrowser(windowStart) && !agentRequest.MatchesBrowser(windowStart) &&
                !windowRequest.MatchesBrowser(agentStart) && !windowRequest.MatchesBrowser(approved),
                "Windowed engine or identity mismatch");
            foreach(var key in new[]{"execution_mode","prepare","require_agent","start_url"})
            {
                var missing=new Map(visible);
                missing.Remove(key);
                Check(!Operation.Valid("request_access",missing),"Windowed Firefox missing "+key);
            }
            visible["execution_mode"]="current_user";
            visible["require_agent"]=false;
            Check(!Operation.Valid("request_access",visible) && BrowserOffer.From(new Proposal(visible))==null,
                "Current user accepted for windowed Firefox");
            var shell=new Map(isolated) {{"browser_engine","chromium_shell"}};
            var shellRequest=new Proposal(shell);
            var shellOffer=BrowserOffer.From(shellRequest);
            var shellStart=shellOffer.Launch(shellRequest);
            Check(Operation.Valid("request_access",shell) && shellStart.Engine=="chromium_shell" &&
                shellStart.UseAgent && !shellOffer.Verification && shellStart.PublicHttps &&
                shellRequest.MatchesBrowser(shellStart) && !agentRequest.MatchesBrowser(shellStart) &&
                !shellRequest.MatchesBrowser(approved) && !shellRequest.MatchesBrowser(agentStart),"Shell scope mismatch");
            bool substitution=false;
            try { shellOffer.Launch(agentRequest); }
            catch (InvalidOperationException) { substitution=true; }
            Check(substitution,"Unexpected Firefox to Shell substitution");
            foreach (var required in new[]{"execution_mode","prepare","require_agent","start_url"})
            {
                var missing=new Map(shell);
                missing.Remove(required);
                Check(!Operation.Valid("request_access",missing),"Shell accepted missing "+required);
            }
            shell["execution_mode"]="current_user";
            shell["require_agent"]=false;
            Check(!Operation.Valid("request_access",shell) && BrowserOffer.From(new Proposal(shell))==null,
                "Same-account Shell accepted");
            Console.WriteLine("PASS independent Chromium Shell proposal, identity, scope, no engine fallback");
            isolated["browser_engine"]="edge";
            Check(!Operation.Valid("request_access",isolated),"Independent Edge substitution");
            isolated.Remove("browser_engine");
            isolated["browser_proxy_port"]="7890";
            Check(!Operation.Valid("request_access",isolated),"Remote independent proxy injection");
            isolated.Remove("browser_proxy_port");
            isolated.Remove("execution_mode");
            Check(!Operation.Valid("request_access",isolated),"Implicit network expansion");
            across["network_scope"]="*";
            Check(!Operation.Valid("request_access",across),"Arbitrary network scope");
            using(var strict=new SiteRoute(launch.Pages,null))
            using(var cross=new SiteRoute(launch.Pages,null,false,true))
            {
                string h;
                Check(cross.Permitted("https://www.iana.org/") && !strict.Permitted("https://www.iana.org/") &&
                    cross.AllowedTarget("CONNECT www.iana.org:443 HTTP/1.1",out h) &&
                    !strict.AllowedTarget("CONNECT www.iana.org:443 HTTP/1.1",out h),"HTTPS scope");
                foreach(var bad in new[]{"localhost","host.local","a.lan","a.home.arpa","intranet","10.0.0.1","127.1",
                    "169.254.169.254","[::1]","u@example.org","example.org:444","a..com","evil.com.","a.internal","user/a.org"})
                    Check(!cross.AllowedTarget("CONNECT "+bad+":443 HTTP/1.1",out h),"Bad CONNECT authority");
                Check(!cross.Permitted("http://example.org/") && !cross.Permitted("https://localhost/") &&
                    !cross.Permitted("https://u@example.org/") && !cross.Permitted("https://example.org:444/"),"Bad public URL");
                bool refused=false;
                try { cross.CheckAddresses("www.iana.org",new[]{System.Net.IPAddress.Loopback}); }
                catch (LiveFailure) { refused=true; }
                Check(refused,"DNS must still be checked");
                cross.Dispose();
                Check(!cross.AllowedTarget("CONNECT www.iana.org:443 HTTP/1.1",out h),"Stale grant");
            }
            launch.Pages=new[]{"https://example.net/"};
            Check(!proposal.MatchesBrowser(launch),"Substituted site");
            args["browser_engine"]="chrome";
            Check(!proposal.Matches(new Proposal(args)) && Operation.Valid("request_access",args),"Browser changed unnoticed");
            args["browser_proxy_port"]="7890";
            Check(!Operation.Valid("request_access",args),"Remote proxy injection");
            args.Remove("browser_proxy_port");
            args["browser_engine"]="firefox";
            Check(!Operation.Valid("request_access",args),"Same-account Firefox accepted");
            args["browser_engine"]="edge";
            args.Remove("start_url");
            Check(!Operation.Valid("request_access",args),"Engine without origin");
            var origin=new[]{"https://www.baidu.com/"};
            var challenge="https://bioc-static.cdn.bcebos.com/pages/ds_svcp.html?test=1";
            foreach (bool nested in new[]{false,true})
            foreach (bool failed in new[]{false,true})
                Check(WebSurface.ChallengeFailure(false,true,nested,failed)=="verification_unavailable" &&
                    WebSurface.ChallengeFailure(false,false,nested,failed)=="verification_scope" &&
                    WebSurface.ChallengeFailure(true,true,nested,failed)==(failed?"navigation":nested?"scope":"verification_required"),
                    "Incorrect verification failure classification");
            Check(VerificationScope.Supports(new[]{"https://www.baidu.com"}) &&
                VerificationScope.Supports(new[]{"https://WWW.BAIDU.COM/"}) &&
                !VerificationScope.Supports(new[]{"https://www.baidu.com/other"}) &&
                VerificationScope.IsChallenge(challenge) &&
                !VerificationScope.IsChallenge(challenge.Replace(".com/",".com.example.org/")) &&
                !VerificationScope.IsChallenge(challenge.Replace("https:","http:")) &&
                !VerificationScope.IsChallenge(challenge.Replace("ds_svcp","other")) &&
                !VerificationScope.Supports(new[]{"https://www.baidu.com.example.org/"}),"Verification origin");
            using (var narrow=new SiteRoute(origin,null))
            using (var opted=new SiteRoute(origin,null,true))
            {
                string domain;
                foreach(string url in VerificationScope.Endpoints(origin).Skip(1))
                {
                    string line="CONNECT "+new Uri(url).Host+":443 HTTP/1.1";
                    Check(!narrow.AllowedTarget(line,out domain) && opted.AllowedTarget(line,out domain) &&
                        !opted.Permitted(url) && !opted.Permitted(challenge),"Verification network and page scopes");
                }
                Check(opted.Sites.Length==1 && opted.Permitted(origin[0]) &&
                    !opted.AllowedTarget("CONNECT other.baidu.com:443 HTTP/1.1",out domain),"Unexpected expansion");
            }
            Check(VerificationDialog.Pixel(new System.Drawing.Size(576,500),new System.Drawing.Point(288,250),false)
                == new System.Drawing.Point(576,400) &&
                !VerificationDialog.Pixel(new System.Drawing.Size(576,500),new System.Drawing.Point(4,4),false).HasValue,
                "Local preview scaling");
            const string host="example.org";
            string[] pages={"https://example.org/"};
            var endpoint=BrowserTask.SelectRoute(pages,BrowserTask.TaskRoute("7890",""));
            Check(endpoint.Address.Equals(System.Net.IPAddress.Loopback) && endpoint.Port==7890,"Local port not bound");
            foreach(var bad in new[]{"0","65536","-1","+80","80/","80:90","080","localhost","1.2.3.4","http://example.org"})
            {
                bool rejected=false;
                try { BrowserTask.TaskRoute(bad,""); } catch(ArgumentException) { rejected=true; }
                Check(rejected,"Invalid proxy port");
            }
            bool excluded=false;
            try { BrowserTask.TaskRoute("7890","*"); } catch(InvalidOperationException) { excluded=true; }
            Check(excluded,"Ignored NO_PROXY");
            var fake=System.Net.IPAddress.Parse("198.18.1.2");
            var real=System.Net.IPAddress.Parse("8.8.8.8");
            using(var direct=new SiteRoute(pages,null))
            using(var via=new SiteRoute(pages,new System.Net.IPEndPoint(System.Net.IPAddress.Loopback,9000)))
            {
                direct.CheckAddresses(host,new[]{real});
                foreach(var ip in new[]{fake,System.Net.IPAddress.Parse("2001:2::2")})
                {
                    bool blocked=false;
                    try { direct.CheckAddresses(host,new[]{real,ip}); }
                    catch(LiveFailure e) { blocked=e.Code=="proxy_required"; }
                    Check(blocked && direct.NeedsProxy(host) && !direct.NeedsProxy("example.net"),"Synthetic route or host mismatch");
                    via.CheckAddresses(host,new[]{ip});
                    direct.BeginVisit(host);
                    Check(!direct.NeedsProxy(host) && !via.NeedsProxy(host),"Stale route diagnostic");
                }
                foreach(var route in new[]{direct,via})
                {
                    bool blocked=false;
                    try { route.CheckAddresses(host,new[]{fake,System.Net.IPAddress.Loopback}); }
                    catch(LiveFailure e) { blocked=e.Code=="scope"; }
                    Check(blocked && !route.NeedsProxy(host),"Private address must stay blocked with or without proxy");
                }
            }
            Console.WriteLine("PASS direct, synthetic, scoped proxy and private-address denial");
        }

        // Hold the first CONNECT on a dedicated loopback socket. Nothing is
        // forwarded to a website. Revocation must close it before proxy timeout.
        private static void RevokeFirefoxLaunch()
        {
            var listener=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
            listener.Start();
            try
            {
                using (var owner=new Coordinator())
                using (var server=new AccessServer(owner))
                using (var client=new Client())
                {
                    Check(SpinWait.SpinUntil(()=>server.Available,3000),"Test pipe unavailable");
                    var pending=client.Tool("request_access",new {mode="browser",prepare=true,
                        execution_mode="independent",require_agent=true,start_url="https://example.org/",
                        network_scope="public_https",permissions=new[]{"read"},duration_minutes=1,purpose="启动撤权测试"});
                    string code=(string)pending["code"];
                    var options=new Options {Kind=SpaceKind.Browser,Engine="firefox",UseAgent=true,
                        Pages=new[]{"https://example.org/"},PublicHttps=true,ShareLocalProxy=true,Minutes=1,
                        BrowserProxyPort=((System.Net.IPEndPoint)listener.LocalEndpoint).Port.ToString()};
                    var loading=Task.Run(delegate {
                        try { owner.Start(options,code); return false; }
                        catch (OperationCanceledException) { return true; }
                    });
                    Check(SpinWait.SpinUntil(()=>listener.Pending() || loading.IsCompleted,25000) &&
                        listener.Pending(),"Browser never contacted test proxy");
                    using (var socket=listener.AcceptTcpClient())
                    {
                        socket.ReceiveTimeout=3200;
                        var stream=socket.GetStream();
                        Check(stream.ReadByte()=='C' && owner.State().Starting,"Expected pending CONNECT");
                        var timer=System.Diagnostics.Stopwatch.StartNew();
                        Check(owner.Revoke(code),"Missing startup approval");
                        try { while (stream.ReadByte()!=-1) {} }
                        catch (IOException ex)
                        {
                            var cause=ex.InnerException as System.Net.Sockets.SocketException;
                            if (cause==null || cause.SocketErrorCode!=System.Net.Sockets.SocketError.ConnectionReset) throw;
                        }
                        Check(timer.ElapsedMilliseconds<3500,"Proxy remained active after cancellation");
                        Console.WriteLine("PASS revoked during Firefox CONNECT, socket closed in {0} ms",timer.ElapsedMilliseconds);
                    }
                    Check(loading.Wait(8000) && loading.Result && owner.State().Space==null &&
                        !owner.State().Starting && !owner.State().Stopping && !owner.State().CleanupFailed &&
                        Equals(client.Tool("get_workspace_status",new {mode="browser"})["state"],"disconnected"),
                        "Revoked launch created a workspace or did not settle");
                }
            }
            finally { listener.Stop(); }
        }

        // Explicit opt-in online integration test. The approval is simulated on a
        // dedicated test pipe. Only follow the example site's link to IANA.
        internal static int PublicBrowser(bool agent=false,bool shell=false)
        {
            if (agent && !shell) RevokeFirefoxLaunch();
            using(var owner=new Coordinator())
            using(var server=new AccessServer(owner))
            {
                Check(SpinWait.SpinUntil(()=>server.Available,3000),"Test pipe unavailable");
                using(var client=new Client())
                {
                    var args=new Map {{"mode","browser"},{"execution_mode",agent?"independent":"current_user"},
                        {"require_agent",agent},{"start_url","https://example.org/"},{"network_scope","public_https"},
                        {"permissions",new[]{"read","interact","view"}},{"prepare",true},{"one_frame",true},
                        {"duration_minutes",2},{"purpose","测试跨站访问"}};
                    if (!agent) args["browser_engine"]="edge";
                    else
                    {
                        if (shell) args["browser_engine"]="chromium_shell";
                        args["permissions"]=new[]{"read","interact"};
                        args.Remove("one_frame");
                    }
                    var pending=client.Tool("request_access",args);
                    var request=owner.State().Request;
                    Check(Equals(pending["network_scope"],"public_https") && owner.State().Space==null,"Preapproval");
                    var options=BrowserOffer.From(request).Launch(request);
                    Console.WriteLine("Opening {0}; agent={1}, approved proxy={2}",options.Engine,options.UseAgent,options.ShareLocalProxy);
                    owner.Start(options,(string)pending["code"]);
                    using(var watch=new UsageSample.ForegroundCheck(owner.State().Space))
                    {
                        var status=client.Tool("get_workspace_status",new {mode="browser"});
                        Check(Equals(status["state"],"connected") && Equals(status["network_scope"],"public_https") &&
                            Equals(status["executionMode"],agent?"independent":"current_user") &&
                            Equals(status["executionIdentity"],agent?"light_space_agent":"current_user") &&
                            Equals(status["engine"],shell?"chromium_shell":agent?"firefox":"edge"),"Mismatch");
                        var id=(string)status["workspace_id"];
                        var read=new {workspace_id=id,offset=0};
                        var first=client.Tool("inspect_controls",read);
                        Check(Equals(first["site"],"example.org"),"Unexpected homepage");
                        var link=((object[])first["controls"]).Cast<Map>().First(x=>Equals(x["role"],"link") &&
                            (Equals(x["value"],"iana.org") || Equals(x["value"],"www.iana.org")));
                        client.Tool("invoke_control",new {workspace_id=id,control_id=link["control_id"]});
                        Map page=null;
                        for(int i=0;i<10;i++)
                        {
                            Thread.Sleep(750);
                            page=client.Tool("inspect_controls",read);
                            if (Equals(page["site"],"www.iana.org") && page["title"].ToString().Contains("Example")) break;
                        }
                        Check(Equals(page["site"],"www.iana.org") && page["title"].ToString().Contains("Example"),"Unexpected destination");
                        if (agent)
                        {
                            Reject(client.Raw("capture_workspace",new {workspace_id=id}),"not_granted");
                            var more=client.Tool("request_access",new {workspace_id=id,mode="browser",
                                execution_mode="independent",require_agent=true,permissions=new[]{"read","interact","view"},
                                one_frame=true,duration_minutes=2,purpose="追加一张结果截图"});
                            Check(Equals(more["change"],"pending") && !Equals(more["code"],pending["code"]),"Amendment");
                            Reject(client.Raw("inspect_controls",read),"awaiting_approval");
                            owner.Authorize((string)more["code"],Rights.Read|Rights.Interact|Rights.View,true);
                            var after=client.Tool("get_workspace_status",new {mode="browser"});
                            Check(Equals(after["workspace_id"],id) && Equals(after["change"],"approved") &&
                                Equals(after["executionIdentity"],"light_space_agent") && Equals(after["network_scope"],"public_https") &&
                                (int)after["expiresIn"] <= (int)status["expiresIn"] &&
                                Equals(client.Tool("inspect_controls",read)["site"],"www.iana.org"),"Lost workspace after grant");
                        }
                        var image=client.Tool("capture_workspace",new {workspace_id=id});
                        Check(((byte[])image["png"]).Length>1500,"Missing PNG");
                        Reject(client.Raw("capture_workspace",new {workspace_id=id}),"not_granted");
                        if (agent) Console.WriteLine("PASS independent view amendment, suspended access, same page and single frame");
                    }
                    client.Tool("revoke_permission",new {workspace_id=owner.State().Space.Id,permission="all"});
                    Check(SpinWait.SpinUntil(()=>owner.State().Space==null && !owner.State().Stopping,7000) &&
                        !owner.State().CleanupFailed,"Public browser left active");
                    Console.WriteLine("PASS simulated approval, MCP {0} example.org to www.iana.org, image, release and shutdown",options.Engine);
                }
            }
            return 0;
        }

        private static void CodeViewChecks()
        {
            const string title="[Extension Development Host] LightSpace.txt - Visual Studio Code";
            const string url="vscode-file://vscode-app/c:/Code/resources/app/out/vs/code/electron-browser/workbench/workbench.html";
            string token=Guid.NewGuid().ToString("N");
            Func<string,string,string,Map> row=(type,path,caption)=>new Map{
                {"type",type},{"url",path},{"title",caption},{"targetId",token}};
            var good=row("page",url,title);
            Check(CodeView.VacantTitle("[Extension Development Host] Visual Studio Code") &&
                !CodeView.VacantTitle(title) && !CodeView.VacantTitle("Other Visual Studio Code"),
                "Vacant workbench title");
            Check(CodeView.SelectPage(new[]{good},title,CodeDocument.FileName,"C:/Code")==token,
                "Expected workbench installation");
            try
            {
                CodeView.SelectPage(new[]{good},title,CodeDocument.FileName,"C:/Other");
                throw new InvalidOperationException("Accepted another installation");
            }
            catch(LiveFailure ex) { if (ex.Code!="code_inactive") throw; }
            Check(CodeView.SelectPage(new[]{row("worker","worker:",""),good},title)==token,"Workbench binding");
            foreach(var group in new[]{
                new[]{good,good},new[]{good,row("page","about:blank","")},new[]{row("page",url,"wrong window")},
                new[]{row("page",url+"?name=LightSpace.txt",title)},new[]{row("page","https://example.org/",title)},
                new[]{row("page",url,"other LightSpace.txt - Visual Studio Code")},
                new[]{row("page",url,"LightSpace.txt - Untitled")},
                new[]{row("page",url,"OtherLightSpace.txt - Visual Studio Code")},new[]{row("worker",url,title)}})
            {
                try { CodeView.SelectPage(group,(string)group[0]["title"]=="wrong window"?title:(string)group[0]["title"]);
                      throw new InvalidOperationException("Accepted ambiguous or unrelated target"); }
                catch(LiveFailure ex) { if(ex.Code!="code_inactive") throw; }
            }
            using(var uniform=new System.Drawing.Bitmap(500,250))
            using(var output=new MemoryStream())
            {
                using(var g=System.Drawing.Graphics.FromImage(uniform))g.Clear(System.Drawing.Color.Black);
                uniform.Save(output,System.Drawing.Imaging.ImageFormat.Png);
                var data=output.ToArray();
                try { using(CodeView.Decode(data)) throw new InvalidOperationException("Uniform renderer frame accepted"); }
                catch(LiveFailure ex) { if(ex.Code!="code_pixels") throw; }
                data[16]=127;
                try { using(CodeView.Decode(data)) throw new InvalidOperationException("Oversize header accepted"); }
                catch(LiveFailure ex) { if(ex.Code!="frame_size") throw; }
            }
            Console.WriteLine("PASS wrong and duplicate pages, foreign workbench, all-black image and oversized PNG refused");
        }

        private static byte[] CodeImage(Client client,string id,string name)
        {
            var shot=client.Raw("capture_workspace",new {workspace_id=id});
            if(Equals(Wire.Field(shot,"isError"),true))throw new InvalidOperationException(Text(shot));
            var items=(object[])shot["content"];
            var info=Wire.Decode((string)((Map)items[0])["text"]);
            var image=(Map)items[1];
            Check(items.Length==2 && Equals(image["type"],"image") && Equals(image["mimeType"],"image/png") &&
                Equals(info["quality"],"VS Code · 临时文档工作台") && !info.ContainsKey("frame_id"),"Unexpected editor access");
            var bytes=AgentProtocol.Bytes(image["data"],8*1024*1024);
            using(var validated=CodeView.Decode(bytes))
                Check(Equals(info["width"],validated.Width) && Equals(info["height"],validated.Height),"Wrong frame dimensions");
            File.WriteAllBytes(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Code-"+name+".png"),bytes);
            Console.WriteLine("VS Code frame "+name+" "+info["width"]+"x"+info["height"]);
            return bytes;
        }

        private static bool injectReopen;
        internal static void TestReopenFailures(string folder)
        {
            if (!injectReopen) return;
            // Only the QA manager can inject these two errors into its disposable extension.
            string path=Path.Combine(folder,"index.js");
            string source=File.ReadAllText(path);
            const string start="async function single(root) {", effect="await open();";
            int declaration=source.IndexOf(start,StringComparison.Ordinal);
            int first=source.IndexOf(effect,StringComparison.Ordinal);
            int last=source.LastIndexOf(effect,StringComparison.Ordinal);
            Check(declaration>=0 && first>declaration && last>first &&
                source.IndexOf(effect,first+effect.Length,StringComparison.Ordinal)==last,"Reopen test anchors");
            source=source.Insert(last+effect.Length," if (trial===4) throw Error('edit');")
                .Insert(last,"if (++trial===3) throw Error('edit'); ")
                .Insert(declaration+start.Length," let trial=0;");
            File.WriteAllText(path,source,Wire.Utf8);
        }

        internal static int CodeTask(bool faults=false)
        {
            injectReopen=faults;
            CodeViewChecks();
            string path=Environment.GetEnvironmentVariable("LIGHTSPACE_TEST_CODE");
            string digest=Environment.GetEnvironmentVariable("LIGHTSPACE_TEST_CODE_SHA256");
            Check(CodeDocument.IsCode(path) && !ApplicationChannel.Running(path),"Need a dedicated idle VS Code");
            using(var file=File.OpenRead(ApplicationChannel.CheckProgram(path)))
                Check(ApplicationJob.Digest(file)==digest,"Unexpected VS Code image");
            using(var owner=new Coordinator())
            using(var server=new AccessServer(owner))
            using(var client=new Client())
            {
                Check(SpinWait.SpinUntil(()=>server.Available,3000),"Unavailable pipe");
                var pending=client.Tool("request_access",new {mode="application",execution_mode="independent",
                    require_agent=true,prepare=true,app_name="实验编辑器",permissions=new[]{"read"},
                    duration_minutes=3,purpose="核对临时文档"});
                var entry=new AppEntry("实验编辑器",path,digest);
                var options=entry.Launch(owner.State().Request);
                owner.Start(options,(string)pending["code"]);
                var space=owner.State().Space;
                var status=client.Tool("get_workspace_status",new {mode="application"});
                Check(Equals(status["executionIdentity"],"light_space_agent") &&
                    Equals(status["workspace_id"],space.Id),"Wrong account");
                var channel=Field<AgentChannel>(Field<ILiveSurface>(space,"live"),"channel");
                var folder=Field<AgentFolder>(channel,"folder");
                var target=Path.Combine(folder.Home,CodeDocument.FileName);
                var id=space.Id;
                using(var watch=new UsageSample.ForegroundCheck(space))
                {
                    Func<Map> inspect=()=>client.Tool("inspect_controls",new {workspace_id=id,offset=0});
                    Func<Map,string,string> control=(snapshot,action)=>(string)((object[])snapshot["controls"]).Cast<Map>()
                        .Single(item=>Equals(item["action"],action))["control_id"];
                    var titles=Wire.Encode(client.Tool("list_app_windows",new{workspace_id=id}));
                    Console.WriteLine("Connected, task windows: "+titles.Substring(0,Math.Min(350,titles.Length)));
                    var page=inspect();
                    Check(Equals(page["text"],""),"Expected empty temporary document");
                    Reject(client.Raw("capture_workspace",new {workspace_id=id}),"not_granted");
                    Reject(client.Raw("set_control_text",new {workspace_id=id,control_id=control(page,"set_text"),
                        value="not granted"}),"not_granted");
                    var more=client.Tool("request_access",new {workspace_id=id,mode="application",
                        execution_mode="independent",require_agent=true,permissions=new[]{"read","interact","view"},
                        one_frame=true,duration_minutes=2,purpose="编辑保存并重开临时文档"});
                    owner.Authorize((string)more["code"],Rights.Read|Rights.Interact|Rights.View,true);
                    var baseline=CodeImage(client,id,"empty");
                    Reject(client.Raw("capture_workspace",new {workspace_id=id}),"not_granted");
                    string saved="";
                    foreach(string value in new[]{"报告草稿：21 + 34 = 待计算","报告终稿：21 + 34 = 55\n核对完成"})
                    {
                        Console.WriteLine("Inspect for edit");
                        string field=control(inspect(),"set_text");
                        client.Tool("set_control_text",new {workspace_id=id,control_id=field,value});
                        page=inspect();
                        Check(Equals(page["text"],value) && File.ReadAllText(target)==saved,"Dirty readback");
                        client.Tool("invoke_control",new {workspace_id=id,control_id=control(page,"invoke")});
                        page=inspect();
                        Check(File.ReadAllText(target)==value && page["title"].ToString().Contains("已保存"),"Save");
                        Console.WriteLine("Saved, reopening");
                        client.Tool("invoke_control",new {workspace_id=id,control_id=control(page,"invoke")});
                        Check(Equals(inspect()["text"],value) && File.ReadAllText(target)==value,"Reopen");
                        saved=value;
                        Console.WriteLine("Confirmed reopened file on disk");
                    }
                    Console.WriteLine("PASS real VS Code: read-only denial, upgrade, two edit/save/reopen cycles and disk check");
                    var addView=client.Tool("request_access",new {workspace_id=id,mode="application",
                        execution_mode="independent",require_agent=true,permissions=new[]{"read","interact","view"},
                        one_frame=false,duration_minutes=1,purpose="核对临时报告的工作台画面"});
                    owner.Authorize((string)addView["code"],Rights.Read|Rights.Interact|Rights.View,false);
                    Thread.Sleep(1200);
                    var final=CodeImage(client,id,"result");
                    Check(!baseline.SequenceEqual(final),"Repeated editor frame");
                    using(var first=CodeView.Decode(baseline))
                    using(var last=CodeView.Decode(final))
                    {
                        Check(first.Size==last.Size,"Changed viewport during this test");
                        int changes=0;
                        for(int y=first.Height/14;y<first.Height/4;y++)
                        for(int x=first.Width/12;x<first.Width/2;x++)
                            if(first.GetPixel(x,y)!=last.GetPixel(x,y)) changes++;
                        Check(changes>140,"No visible document change in the editor area");
                        Console.WriteLine("Changed pixels inside document region: "+changes);
                    }
                    client.Tool("revoke_permission",new {workspace_id=id,permission="view"});
                    Reject(client.Raw("capture_workspace",new {workspace_id=id}),"not_granted");
                    Console.WriteLine("PASS editor frames through stdio, single capture consumed, additional view and revocation");
                    // Pause at the second worker confirmation over the actual MCP channel.
                    Func<string> pauseClosed=()=>{
                        string token=control(inspect(),"invoke");
                        int count=0;
                        owner.TestBoundary=step=>{
                            if (step=="permit_invoke_control" && ++count==2) owner.Pause(true);
                        };
                        try
                        {
                            Reject(client.Raw("invoke_control",new {workspace_id=id,control_id=token}),"partial");
                            Check(count==2 && owner.State().Paused && File.ReadAllText(target)==saved,
                                "Reopen was not cancelled");
                            Check(!Wire.Encode(space.AppWindows()).Contains(CodeDocument.FileName),"Unexpected tab");
                        }
                        finally { owner.TestBoundary=null; owner.Pause(false); }
                        return token;
                    };
                    string reopen=pauseClosed();
                    Console.WriteLine("PASS pause after tab close prevents reopen, persisted bytes intact");
                    Reject(client.Raw("invoke_control",new {workspace_id=id,control_id=reopen}),"inspect_required");
                    var recovery=inspect();
                    Check(((object[])recovery["controls"]).Length==1 &&
                        Equals(recovery["text"],saved) && Wire.Encode(recovery).Contains("恢复 LightSpace.txt 标签页"),
                        "Missing recovery control");
                    client.Tool("revoke_permission",new {workspace_id=id,permission="interact"});
                    var limited=inspect();
                    Reject(client.Raw("invoke_control",new {workspace_id=id,
                        control_id=control(limited,"invoke")}),"not_granted");
                    Check(!Wire.Encode(space.AppWindows()).Contains(CodeDocument.FileName),"Read triggered recovery");
                    var restoreGrant=client.Tool("request_access",new {workspace_id=id,mode="application",
                        execution_mode="independent",require_agent=true,permissions=new[]{"read","interact"},
                        duration_minutes=1,purpose="恢复已核对的临时标签页"});
                    owner.Authorize((string)restoreGrant["code"],Rights.Read|Rights.Interact,false);
                    Reject(client.Raw("invoke_control",new {workspace_id=id,
                        control_id=control(limited,"invoke")}),"inspect_required");
                    string expired=control(inspect(),"invoke");
                    inspect();
                    Reject(client.Raw("invoke_control",new {workspace_id=id,control_id=expired}),"stale");
                    if (faults)
                    {
                        foreach (bool opened in new[]{false,true})
                        {
                            string candidate=control(inspect(),"invoke");
                            Reject(client.Raw("invoke_control",new {workspace_id=id,control_id=candidate}),"partial");
                            Reject(client.Raw("invoke_control",new {workspace_id=id,control_id=candidate}),"inspect_required");
                            var fresh=inspect();
                            Check(((object[])fresh["controls"]).Length==(opened?2:1) &&
                                Equals(fresh["text"],saved) && File.ReadAllText(target)==saved &&
                                Wire.Encode(space.AppWindows()).Contains(CodeDocument.FileName)==opened,
                                "Unexpected tab or content after reopen fault");
                            Console.WriteLine("PASS failed "+(opened?"after":"before")+" showing tab, fresh read consistent, no replay");
                        }
                    }
                    else client.Tool("invoke_control",new {workspace_id=id,control_id=control(inspect(),"invoke")});
                    var revived=inspect();
                    Check(((object[])revived["controls"]).Length==2 && Equals(revived["text"],saved) &&
                        File.ReadAllText(target)==saved,"Unverified restoration");
                    Console.WriteLine("PASS read-only and old control denied, new grant and fresh ID restored exact bytes");
                    pauseClosed();
                    string pendingId=control(inspect(),"invoke");
                    // Only mutate the disposable synthetic document. An already
                    // issued recovery ticket must not open a different document.
                    File.WriteAllText(target,"changed during pause",new System.Text.UTF8Encoding(false));
                    Reject(client.Raw("invoke_control",new {workspace_id=id,control_id=pendingId}),"code_verify");
                    Reject(client.Raw("inspect_controls",new {workspace_id=id,offset=0}),"code_verify");
                    Check(File.ReadAllText(target)=="changed during pause" &&
                        !Wire.Encode(space.AppWindows()).Contains(CodeDocument.FileName),"Changed document opened");
                    Console.WriteLine("PASS recovery refused disk changes both before and after issuing an ID");
                }
                client.Tool("revoke_permission",new {workspace_id=id,permission="all"});
                var blocked=client.Raw("inspect_controls",new {workspace_id=id,offset=0});
                Check(Equals(Wire.Field(blocked,"isError"),true),"Unexpected read after release");
                Console.WriteLine("PASS denied read after release, testing explicit stop separately");
                owner.Stop("VS Code test");
                Check(!owner.State().CleanupFailed && !Directory.Exists(folder.Root),"Workspace cleanup");
                Console.WriteLine("PASS task directory disposed");
            }
            return 0;
        }

        private static void ModePolicy()
        {
            foreach(string variant in new[]{"parent","sibling","duplicate","missing","sameLabel","miss"})
            {
                var proof=new NativeSurface.PressProof();
                proof.Observe(false,false,true,variant!="sibling");
                if (variant!="missing") proof.Observe(true,true,variant!="miss",false);
                if (variant=="duplicate") proof.Observe(true,true,true,false);
                if (variant=="sameLabel") proof.Observe(true,false,false,false);
                Check(proof.Unique==(variant=="parent"),"Control ambiguity: "+variant);
            }
            long hz=System.Diagnostics.Stopwatch.Frequency;
            Check(NativeSurface.PressFresh(hz,31*hz-hz/5,31*hz) &&
                !NativeSurface.PressFresh(hz,31*hz,31*hz+1) &&
                !NativeSurface.PressFresh(hz,hz,hz+hz/5+1) &&
                !NativeSurface.PressFresh(hz,2*hz,2*hz-1),"Independent press deadlines");
            Console.WriteLine("PASS press deadlines: exact boundary, expired ID, delayed approval, reversed clock");
            Console.WriteLine("PASS press eligibility: ancestor, overlay, duplicate, missing, same label and miss");
            var press=new Map {{"mode","application"},{"execution_mode","independent"},{"require_agent",true},
                {"prepare",true},{"purpose","切换工具"},{"duration_minutes",2},{"permissions",new object[]{"read","interact","press"}}};
            Check(Operation.Valid("request_access",press),"Independent Qt press rejected");
            foreach(string missing in new[]{"execution_mode","require_agent"})
            {
                var invalid=new Map(press);
                invalid.Remove(missing);
                Check(!Operation.Valid("request_access",invalid),"Missing identity for press");
            }
            var webOnly=new Map(press);
            webOnly["mode"]="browser";
            var noAction=new Map(press);
            noAction["permissions"]=new object[]{"read","press"};
            var personal=new Map(press);
            personal["execution_mode"]="current_user";
            personal["require_agent"]=false;
            Check(!Operation.Valid("request_access",webOnly) && !Operation.Valid("request_access",noAction) &&
                !Operation.Valid("request_access",personal) &&
                !Operation.Valid("press_app_control",new Map {{"workspace_id","test"},{"control_id",Guid.NewGuid().ToString("N")},{"x",4}}),
                "Unexpected Qt press route");
            foreach (string mode in new[]{"window","browser","application","files","lab"})
            foreach (string route in new[]{"independent","current_user","shared_window","unknown","",null})
            foreach (bool agent in new[]{true,false})
            {
                var args=new Map{{"mode",mode},{"permissions",new object[]{"read"}},{"purpose","测试模式"},
                    {"duration_minutes",3},{"require_agent",agent},{"execution_mode",route},{"prepare",true}};
                bool valid=mode=="window" ? route=="shared_window" && !agent :
                    (mode=="browser" || mode=="application") && route==(agent?"independent":"current_user");
                Check(Operation.Valid("request_access",args)==valid,"route combination");
                if(valid)
                {
                    var proposal=new Proposal(args);
                    Check(proposal.AllowsIdentity(agent) && !proposal.AllowsIdentity(!agent),"route identity");
                    var legacy=new Map(args);
                    legacy.Remove("execution_mode");
                    Check(!proposal.Matches(new Proposal(legacy)),"route lost during retry");
                }
                args["app_name"]="图形工作台";
                Check(Operation.Valid("request_access",args)==(valid && mode=="application"),"named route");
                args.Remove("app_name");
                args["start_url"]="https://example.org/";
                Check(Operation.Valid("request_access",args)==(valid && mode=="browser" && agent),"site identity");
                args.Remove("start_url");
                args.Remove("require_agent");
                Check(!Operation.Valid("request_access",args),"implicit account");
            }
            var old=new Map{{"mode","application"},{"permissions",new object[]{"read"}},{"purpose","旧版"},
                {"duration_minutes",3},{"require_agent",false},{"app_name","测试"},{"prepare",true}};
            Check(!Operation.Valid("request_access",old),"legacy false cannot launch named app");
            old["require_agent"]=true;
            Check(Operation.Valid("request_access",old),"legacy independent proposal");
            Console.WriteLine("PASS explicit route/identity matrix, legacy named launch and site binding");
        }

        private static void PendingExpiry()
        {
            long now = 100;
            using (var broker = new Coordinator(() => Interlocked.Read(ref now)))
            {
                broker.Start(new Options { Kind = SpaceKind.Files, Minutes = 10, SampleFiles = true });
                var connection = new Connection();
                broker.Invoke(connection, "request_access", new Map());
                Interlocked.Add(ref now, 120001);
                bool refused = false;
                try { broker.Authorize(connection.Code, Rights.Read, false); }
                catch (InvalidOperationException) { refused = true; }
                Check(refused && SpinWait.SpinUntil(() => broker.State().Code == null, 2000) &&
                    !broker.CanDeliver(connection) && broker.State().Space.Valid, "Pair code did not expire");
                Console.WriteLine("PASS: pairing lifetime is independent of the longer local task");
            }
        }

        private static void PushRequests(Coordinator owner)
        {
            owner.Start(new Options { Kind = SpaceKind.Files, Minutes = 10, SampleFiles = true, AllowOutputs = true });
            using (var client = new Client())
            {
                var request = new { mode = "files", purpose = "整理样本甲", permissions = new[] { "read", "write" }, duration_minutes = 3 };
                var schema = (Map)((Map)((object[])client.Call("tools/list", new { })["tools"])[0])["inputSchema"];
                Check(((Map)schema["properties"]).Count == 13 && ((Map)schema["properties"]).ContainsKey("network_scope") && ((Map)schema["properties"]).ContainsKey("execution_mode") && ((object[])schema["required"]).Length == 0, "Proposal schema missing");
                foreach (var bad in new object[] {
                    new { mode="application",purpose="x",app_name=@"C:\test.exe",prepare=true,require_agent=true,duration_minutes=1,permissions=new[]{"read"} },
                new { mode="application",purpose="x",app_name="程序",prepare=true,require_agent=false,duration_minutes=1,permissions=new[]{"read"} },
                new { mode="browser",purpose="x",start_url="https://example.org/?token=sample",prepare=true,require_agent=true,duration_minutes=1,permissions=new[]{"read"} },
                new { mode="window",purpose="x",prepare=true,require_agent=true,duration_minutes=1,permissions=new[]{"read","interact"} },
                new { purpose = "x" }, new { mode = "files", purpose = "x", permissions = new[] { "read" }, duration_minutes = 1, approved = true },
                    new { mode = "files", purpose = "x", permissions = new[] { "read" }, duration_minutes = 1, require_agent = "true" },
                    new { require_agent = true },
                    new { mode = "files", purpose = "x", permissions = new[] { "read" }, duration_minutes = 61 },
                    new { mode = "files", purpose = "x", permissions = new[] { "read" }, duration_minutes = 0 },
                    new { mode = "files", purpose = "x", permissions = new[] { "read" }, duration_minutes = 1, one_frame = false },
                    new { mode = "files", purpose = "x", permissions = new[] { "write","write" }, duration_minutes = 1 },
                    new { mode = "files", purpose = "x", permissions = new[] { "stop" }, duration_minutes = 1 },
                    new { mode = "files", purpose = "x", permissions = new[] { "all" }, duration_minutes = 1 },
                    new { mode = "files", purpose = "x\u202e已授权", permissions = new[] { "read" }, duration_minutes = 1 } })
                {
                    bool invalid = false;
                    try { client.Raw("request_access", bad); } catch (ArgumentException) { invalid = true; }
                    Check(invalid && owner.State().Code == null, "Bad proposal reached manager");
                }
                Reject(client.Raw("request_access", new { mode = "note", purpose = "x", permissions = new[] { "read" }, duration_minutes = 1 }), "scope_mismatch");
                Reject(client.Raw("request_access", new { mode = "files", purpose = "x", permissions = new[] { "view" }, duration_minutes = 1 }), "scope_mismatch");
                Reject(client.Raw("request_access", new { mode = "files", purpose = "x", permissions = new[] { "read" }, duration_minutes = 1, require_agent = true }), "identity_mismatch");
                Check(owner.State().Code == null, "Host was offered for an independent request");
                var ask = client.Tool("request_access", request);
                string code = (string)ask["code"];
                Check(!ask.ContainsKey("workspace_id") && (int)ask["maxGrantSeconds"] == 180 &&
                    !owner.State().Approved && owner.State().Rights == Rights.None, "Proposal auto-approved");
                Reject(client.Raw("list_files", new { workspace_id = owner.State().Space.Id }), "awaiting_approval");
                Check(Equals(client.Tool("request_access", request)["code"], code), "Duplicate request replaced code");
                Reject(client.Raw("request_access", new { mode = "files", purpose = "乙", permissions = new[] { "read" }, duration_minutes = 3 }), "request_conflict");
                Check(owner.State().Request.Purpose == request.purpose && !String.Join("", owner.History()).Contains(request.purpose), "Changed request or leaked purpose");
                bool denied = false;
                try { owner.Authorize(code, Rights.Read | Rights.Stop, false); } catch (InvalidOperationException) { denied = true; }
                Check(denied && !owner.State().Approved, "Expanded grant");
                denied = false;
                try { owner.Authorize(code, Rights.Read, false, 4); } catch (InvalidOperationException) { denied = true; }
                Check(denied && !owner.State().Approved, "Expanded grant duration");
                owner.Authorize(code, Rights.Read, false, 1);
                var state = client.Tool("get_workspace_status", new { });
                Check(Equals(state["executionIdentity"], "current_user"), "Unexpected current account identity");
                var id = new { workspace_id = state["workspace_id"] };
                Check((int)state["expiresIn"] <= 60 && (int)client.Tool("list_authorized_resources", id)["expiresIn"] <= 60 &&
                    ((object[])state["permissions"]).Length == 1, "Grant not narrowed");
                Reject(client.Raw("write_output", new { workspace_id = id.workspace_id, name = "x.txt", text = "x" }), "not_granted");
                var ack=client.Tool("revoke_permission", new { workspace_id = id.workspace_id, permission = "all" });
                Check(Equals(ack["revoked"],"all") && Equals(client.Tool("get_workspace_status",new {})["state"],"disconnected"),
                    "Missing full revocation acknowledgement");
                Check(Equals(Wire.Field(client.Raw("list_files",id),"isError"),true),"Old task accessible after release");
                Check(owner.State().Code == null && owner.State().Space.Valid, "Completion should release only assistant");
            }
            owner.Stop("申请验收");
            Console.WriteLine("PASS: structured MCP push, unsafe requests, scope, conflict, reduced approval and completion");
        }

        private static void PendingChange()
        {
            long tick=50;
            using(var c=new Coordinator(()=>Interlocked.Read(ref tick)))
            {
                var a=new Connection();
                c.Start(new Options {Kind=SpaceKind.Files,Minutes=15,SampleFiles=true,AllowOutputs=true});
                var space=c.State().Space;
                var ask=Wire.Decode(Wire.Encode(new{mode="files",purpose="读样本",duration_minutes=6,
                    permissions=new[]{"read"},require_agent=false}));
                c.Invoke(a,"request_access",ask);
                string first=a.Code;
                c.Authorize(first,Rights.Read,false);
                var extension=Wire.Decode(Wire.Encode(new {mode="files",purpose="生成样本结果",duration_minutes=10,
                    permissions=new[]{"read","write"},require_agent=false,workspace_id=space.Id}));
                var wrong=new Map(extension);
                wrong["require_agent"]=true;
                Check(c.Invoke(a,"request_access",wrong) is ToolFailure && c.State().Approved,"Changed identity");
                wrong=new Map(extension);
                wrong["workspace_id"]=Guid.NewGuid().ToString("N");
                Check(c.Invoke(a,"request_access",wrong) is ToolFailure && c.State().Approved,"Wrong task");
                Check(c.Invoke(new Connection(),"request_access",extension) is ToolFailure,"Different connection");
                c.Pause(true);
                Check(c.Invoke(a,"request_access",extension) is ToolFailure,"Paused grant");
                c.Pause(false);
                Check(!(c.Invoke(a,"request_access",extension) is ToolFailure) && !c.State().Approved,"Unexpected grant");
                bool invalid=false;
                try { c.Authorize(first,Rights.Read|Rights.Write,false); } catch(InvalidOperationException) { invalid=true; }
                string second=a.Code;
                Interlocked.Add(ref tick,60000);
                Check(invalid && !(c.Invoke(a,"request_access",extension) is ToolFailure) &&
                    second==a.Code && c.State().PairSeconds==60,"Old consent or replay extended grant");
                Interlocked.Add(ref tick,60001);
                var status=c.Invoke(a,"get_workspace_status",new Map());
                Check(!(status is ToolFailure) && c.State().Space==space && c.State().Approved && a.Code!=second &&
                    a.Rights==Rights.Read && a.ChangeResult=="expired" && c.State().PairSeconds==240,"Timeout expanded rights");
                Check(!(c.Invoke(a,"request_access",extension) is ToolFailure),"Change was lost");
                c.Authorize(a.Code,Rights.Read|Rights.Write,false,10);
                Check(c.State().Approved && c.State().PairSeconds==240 && a.Rights==(Rights.Read|Rights.Write),
                    "Reauthorization extended connection");
            }
            Console.WriteLine("PASS consent change: wrong pipe, ID, identity, pause, old code, pending replay, timeout, deadline");
        }

        private static void GrantExpiry()
        {
            long time = 1000;
            using (var broker = new Coordinator(() => Interlocked.Read(ref time)))
            {
                broker.Start(new Options { Kind = SpaceKind.Files, Minutes = 10, SampleFiles = true });
                var client = new Connection();
                var args = Wire.Decode(Wire.Encode(new { mode = "files", purpose = "审核", permissions = new[] { "read" }, duration_minutes = 1 }));
                broker.Invoke(client, "request_access", args);
                Interlocked.Add(ref time, 90000);
                broker.Authorize(client.Code, Rights.Read, false);
                Check(broker.State().PairSeconds == 60, "Approval did not start timer");
                Interlocked.Add(ref time, 59000);
                broker.Authorize(client.Code, Rights.Read, false);
                broker.Invoke(client, "request_access", args);
                Check(broker.State().PairSeconds == 1, "Update reset deadline");
                var t = broker.State().Space;
                var gate = Field<object>(Field<FileTask>(t, "files"), "gate");
                Task<object> result;
                lock (gate)
                {
                    result = Task.Run(() => broker.Invoke(client, "read_file", new Map {
                        { "workspace_id", t.Id }, { "source", "input" }, { "name", "项目计划.md" } }));
                    Check(SpinWait.SpinUntil(() => broker.State().Busy, 3000), "Read did not start");
                    Interlocked.Add(ref time, 1000);
                }
                Check(result.Wait(3000) && result.Result is ToolFailure && !broker.CanDeliver(client), "Read leaked after expiry");
                Check(SpinWait.SpinUntil(() => broker.State().Code == null, 2000) && broker.State().Space == t && t.Valid,
                    "Expired grant did not leave task intact");
                var fresh = new Connection();
                args["duration_minutes"] = 60;
                broker.Invoke(fresh, "request_access", args);
                broker.Authorize(fresh.Code, Rights.Read, false);
                Check(broker.State().PairSeconds == broker.State().Seconds && !broker.CanDeliver(client), "Local task deadline exceeded");
            }
            Console.WriteLine("PASS: approval time, no renewal, in-flight suppression, automatic disconnect and local task cap");
        }

        private static void ConcurrentRevocation(Coordinator owner)
        {
            owner.Start(new Options { Kind = SpaceKind.Files, SampleFiles = true, AllowOutputs = true });
            using (var client = new Client())
            {
                string code = (string)client.Tool("request_access", new { })["code"];
                using (var interloper = new Client())
                {
                    Reject(interloper.Raw("request_access", new { }), "connection_unavailable");
                    Check(owner.State().Code == code && !owner.State().Approved, "Another connection took the slot");
                }
                owner.Authorize(code, Rights.Write, false);
                var t = owner.State().Space;
                var status = client.Tool("get_workspace_status", new { });
                string id = (string)status["workspace_id"];
                var task = new { workspace_id = id };
                var allowed = client.Tool("list_authorized_resources", task);
                var scope = (Map)allowed["resources"];
                Check(scope["inputCount"] == null && scope["text"] == null && Equals(scope["canExport"], false) &&
                    Equals(scope["write"], "staged_text_only") && !Wire.Encode(allowed).Contains(t.Inputs[0]), "Write grant disclosed inputs");
                Reject(client.Raw("list_files", task), "not_granted");
                bool refused = false;
                try { owner.Authorize(code, Rights.View, false); } catch (InvalidOperationException) { refused = true; }
                Check(refused && owner.State().Rights == Rights.Write, "Invalid grant changed rights");
                owner.Authorize(code, Rights.Read, false);
                var test = new { workspace_id = id, source = "input", name = "项目计划.md" };
                var gate = Field<object>(Field<FileTask>(t, "files"), "gate");
                foreach (var action in new[] { "pause", "edit", "revoke" })
                {
                    Task<Map> io;
                    lock (gate)
                    {
                        io = Task.Run(() => client.Raw("read_file", test));
                        Check(SpinWait.SpinUntil(() => owner.State().Busy, 3000), "Operation never started");
                        if (action == "pause") owner.Pause(true);
                        else if (action == "edit") owner.Authorize(code, Rights.Write, false);
                        else owner.Revoke(code);
                    }
                    Check(io.Wait(5000), "In-flight read stalled");
                    Check(Equals(Wire.Field(io.Result, "isError"), true) && !Text(io.Result).Contains("摄影作品"), "Read leaked after " + action);
                    if (action == "pause") { Reject(io.Result, "expired"); owner.Pause(false); }
                    if (action == "edit")
                    {
                        Reject(io.Result, "expired");
                        Reject(client.Raw("read_file", test), "not_granted");
                        owner.Authorize(code, Rights.Read, false);
                    }
                }
                Check(!owner.State().Approved && owner.State().Space == t && t.Valid && t.ReadFile("项目计划.md", false).Contains("摄影作品"),
                    "Local task should survive connection revocation");
            }
            owner.Stop("权限并发验收");
            Console.WriteLine("PASS: competing connection denied, write-only metadata, in-flight read suppressed on pause, grant change and revoke");
        }

        private static void PreviewPriority(Coordinator owner)
        {
            owner.Start(new Options { Kind = SpaceKind.Note, NoteTitle = "原文" });
            var t = owner.State().Space;
            var client = new Connection();
            owner.Invoke(client, "request_access", new Map());
            owner.Authorize(client.Code, Rights.View | Rights.Write, true);
            var update = new Map { {"workspace_id", t.Id}, {"title", "不可写入"}, {"body", "测试"} };

            // A local operator is never treated as a scheduled preview. A
            // delayed timer is dropped if the task was claimed after Sync.
            owner.Local(t, x =>
            {
                Check(!owner.Local(x, y => { throw new Exception("Ran competing preview"); }, null, true),
                    "Automatic preview must yield");
                Check(Wire.Encode(owner.Invoke(client, "update_note", update)).Contains("busy "),
                    "A human operation was queued over");
            }, null);
            owner.Local(t, x =>
            {
                var capture = owner.Invoke(client, "capture_workspace", new Map {{"workspace_id", x.Id}});
                Check(capture is ToolFailure && Wire.Encode(capture).Contains("busy ") && client.LastCapture == 0 &&
                    owner.State().OneFrame, "Bounded wait spent a capture or its rate limit");
            }, null, true);

            foreach (string action in new[] { "pause", "edit", "revoke" })
            {
                owner.Local(t, x =>
                {
                    var pending = Task.Run(() => owner.Invoke(client, "update_note", update));
                    Check(SpinWait.SpinUntil(() => Field<int>(owner, "previewWaiters") > 0, 2000), "No preview wait");
                    if (action == "pause") { owner.Pause(true); owner.Pause(false); }
                    else if (action == "edit") owner.Authorize(client.Code, Rights.Write, false);
                    else owner.Revoke(client.Code);
                    Check(pending.Wait(2000) && pending.Result is ToolFailure && Wire.Encode(pending.Result).Contains("expired "),
                        "A command survived " + action);
                }, null, true);
                Check(t.Title == "原文" && !owner.State().Busy, "Pending write ran after " + action);
            }
            owner.Stop("自动预览并发验收");
            Console.WriteLine("PASS: previews yield, bounded wait preserves single frame, pending writes cancelled on pause, edit and revoke");
        }

        internal static void Run(Coordinator owner)
        {
            Messages();
            PendingExpiry();
            PushRequests(owner);
            GrantExpiry();
            PendingChange();
            ConcurrentRevocation(owner);
            PreviewPriority(owner);
        }

        internal static void RenewWindow(Coordinator owner)
        {
            using (var client = new Client())
            {
                string code = (string)client.Tool("request_access", new { })["code"];
                owner.Authorize(code, Rights.View, false);
                string id = (string)client.Tool("get_workspace_status", new { })["workspace_id"];
                var task = new { workspace_id = id };
                var first = client.Tool("list_windows", task);
                Check(((object[])first["windows"]).Length == 1 && !Wire.Encode(first).Contains("同名测试"),
                    "Window list exposed the desktop or a title");
                string old = (string)((Map)((object[])first["windows"])[0])["window_id"];
                owner.Authorize(code, Rights.View, true);
                var next = client.Tool("list_windows", task);
                string fresh = (string)((Map)((object[])next["windows"])[0])["window_id"];
                Check(old.Length == 32 && fresh.Length == 32 && fresh != old, "Window identifier was reused");
                Reject(client.Raw("capture_window", new { workspace_id = id, window_id = old }), "expired_id");
                var frame = client.Tool("capture_window", new { workspace_id = id, window_id = fresh });
                Check(((byte[])frame["png"]).SequenceEqual(owner.State().Space.LastFrame.Png), "Window result not the selected preview");
                Reject(client.Raw("list_windows", task), "not_granted");
            }
        }
    }
}
