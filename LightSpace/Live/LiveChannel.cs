using System;
using System.IO;
using System.Drawing;
using System.Net;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // A task fixed at creation. No desktop, process, URL, handle, source code,
    // selector, command line or executable can be supplied by the MCP client.
    internal static class LiveServer
    {
        internal static void IndependentBrowser(Stream pipe, Map request, string desktop)
        {
            WebSurface web;
            try
            {
                bool proxy = request.ContainsKey("loopbackPort");
                bool cross = request.ContainsKey("publicHttps");
                if (cross)
                {
                    AgentProtocol.Check(AgentProtocol.Flag(request["publicHttps"]));
                    if (proxy) AgentProtocol.Keys(request,"op","pages","publicHttps","loopbackPort","ipv6");
                    else AgentProtocol.Keys(request,"op","pages","publicHttps");
                }
                else if (proxy) AgentProtocol.Keys(request, "op", "pages", "loopbackPort", "ipv6");
                else AgentProtocol.Keys(request, "op", "pages");
                var pages = Array.ConvertAll(AgentProtocol.Items(request["pages"], 8), item => AgentProtocol.Text(item, 2048));
                var endpoint = proxy ? new IPEndPoint(AgentProtocol.Flag(request["ipv6"]) ?
                    IPAddress.IPv6Loopback : IPAddress.Loopback, AgentProtocol.Number(request["loopbackPort"], 1, 65535)) : null;
                web = new WebSurface((string)request["op"], desktop, pages, endpoint, CancellationToken.None, false, cross);
            }
            catch (Exception error) { Fail(pipe, error, "launch"); return; }
            using (web) Serve(pipe, web);
        }

        internal static void Fail(Stream pipe, Exception error, string fallback)
        {
            var failure = error as LiveFailure;
            Wire.Write(pipe, Wire.Encode(new { ok = false, error = failure != null ? failure.Code : fallback }), Wire.MaxReply);
        }

        // Keep this challenge and reply inside one locked pipe exchange. The
        // window thread may have spent seconds redrawing or traversing UIA.
        // Recheck the original grant immediately before a state-changing call.
        private static void BeforeDispatch(Stream pipe)
        {
            string id=Guid.NewGuid().ToString("N");
            Wire.Write(pipe,Wire.Encode(new { ready=id }),256);
            var ack=Wire.Decode(Wire.Read(pipe,256));
            AgentProtocol.Keys(ack,"ready","allow");
            if (!Equals(id,ack["ready"]) || !Equals(true,ack["allow"])) throw new LiveFailure("expired");
        }

        internal static Map Reply(Stream pipe,Func<bool> authorize,bool overview=false,bool gesture=false)
        {
            var result=Wire.Decode(Wire.Read(pipe,Wire.MaxReply));
            // One action can have several effects (e.g. eight drag segments).
            // Do not cache an affirmative reply, and never allow an unbounded exchange.
            for(int step=0;result.ContainsKey("ready");step++)
            {
                // An overview covers at most 32 windows with at most four
                // print attempts each. A native drag can need four render
                // checks, a down, eight moves and a final drop confirmation.
                // A Qt drag performs two one-shot comparisons plus ten checks.
                if (step>=(overview ? 32*4 : gesture ? 14 : 12) || authorize==null) throw new InvalidDataException();
                AgentProtocol.Keys(result,"ready");
                string id=AgentProtocol.Text(result["ready"],32);
                AgentProtocol.Check(LiveCommon.IsId(id));
                bool allowed=false;
                try { allowed=authorize(); } catch { }
                Wire.Write(pipe,Wire.Encode(new {ready=id,allow=allowed}),256);
                result=Wire.Decode(Wire.Read(pipe,Wire.MaxReply));
                if (!allowed)
                {
                    AgentProtocol.Keys(result,"ok","error");
                    var code=Wire.Field(result,"error") as string;
                    if (!Equals(result["ok"],false) || code!="expired" && code!="partial")
                        throw new InvalidDataException();
                    return result;
                }
            }
            return result;
        }

        internal static void Serve(Stream pipe, ILiveSurface surface, CodeDocument editor=null)
        {
            var app=surface as NativeSurface;
            var browser=surface as WebSurface;
            if (app!=null) app.Confirm=()=>BeforeDispatch(pipe);
            bool project=editor!=null && editor.Project!=null;
            if (project && app==null) throw new LiveFailure("scope");
            if (project) Wire.Write(pipe, Wire.Encode(new { ok=true, pythonProject=true }), Wire.MaxReply);
            else Wire.Write(pipe, Wire.Encode(new { ok = true }), Wire.MaxReply);
            int finishing = 0;
            using (var poll = new Timer(delegate
            {
                if (Volatile.Read(ref finishing) == 0 && !surface.Valid)
                    try { pipe.Dispose(); } catch (IOException) { }
            }, null, 500, 500))
            try
            {
                while (surface.Valid)
                {
                    Map request;
                    try { request = Wire.Decode(Wire.Read(pipe, 65536)); }
                    catch (IOException) { return; }
                    catch (ObjectDisposedException) { return; }
                    try
                    {
                        string name = Wire.Field(request, "op") as string;
                        if (name == "close")
                        {
                            AgentProtocol.Keys(request, "op");
                            Interlocked.Exchange(ref finishing, 1);
                            Wire.Write(pipe, Wire.Encode(new { ok = true }), Wire.MaxReply);
                            return;
                        }
                        var reply = new Map { { "ok", true } };
                        if (editor!=null && name!="inspect" && name!="invoke" && name!="set_text" &&
                            name!="frame" && name!="app_windows" && !(project && name=="project_snapshot"))
                        {
                            editor.Invalidate();
                            throw new LiveFailure("unsupported");
                        }
                        switch (name)
                        {
                            case "project_snapshot":
                                AgentProtocol.Keys(request, "op");
                                if (!project) throw new LiveFailure("unsupported");
                                editor.Invalidate();
                                app.CheckEditor();
                                BeforeDispatch(pipe);
                                reply["project"] = editor.Project.Snapshot(app, delegate { BeforeDispatch(pipe); });
                                break;
                            case "app_windows":
                                AgentProtocol.Keys(request, "op");
                                if (app==null) throw new LiveFailure("unsupported");
                                string caption=project ? app.CheckEditor() : null;
                                var windows=app.ListAppWindows();
                                if (project) CodeProject.CheckWindow(windows,caption);
                                reply["windows"]=windows;
                                break;
                            case "select_app_window":
                                AgentProtocol.Keys(request, "op", "window_id");
                                if (!(surface is NativeSurface)) throw new LiveFailure("unsupported");
                                ((NativeSurface)surface).SelectAppWindow(AgentProtocol.Text(request["window_id"], 32));
                                break;
                            case "inspect":
                                AgentProtocol.Keys(request, "op", "offset");
                                int offset=AgentProtocol.Number(request["offset"],0,500000);
                                if (editor==null) reply.Add("page",surface.Inspect(offset));
                                else
                                {
                                    try
                                    {
                                        app.CheckEditor(true);
                                        reply.Add("page",editor.Inspect(offset));
                                        if (!project) app.CheckEditor();
                                    }
                                    catch { editor.Invalidate(); throw; }
                                }
                                break;
                            case "press":
                            case "invoke":
                            case "set_text":
                                AgentProtocol.Keys(request, "op", "id", "value");
                                string id = AgentProtocol.Text(request["id"], 32), value = AgentProtocol.Text(request["value"], LiveCommon.MaxValue);
                                AgentProtocol.Check(LiveCommon.IsId(id) && (name == "set_text" || value == ""));
                                LiveCommon.CheckText(value);
                                if (name=="press" && app==null) throw new LiveFailure("unsupported");
                                if (browser!=null)
                                    browser.Act(id,name,value,delegate { BeforeDispatch(pipe); return true; });
                                else if (editor!=null)
                                {
                                    app.CheckEditor();
                                    editor.Act(id,name,value,app);
                                }
                                else surface.Act(id,name,value);
                                break;
                            case "open":
                                AgentProtocol.Keys(request, "op", "index");
                                if (browser==null) throw new LiveFailure("unsupported");
                                browser.Open(AgentProtocol.Number(request["index"],0,7),
                                    delegate { BeforeDispatch(pipe); return true; });
                                break;
                            case "scroll":
                                AgentProtocol.Keys(request, "op", "percent");
                                if (browser==null) throw new LiveFailure("unsupported");
                                reply.Add("position", browser.Scroll(AgentProtocol.Number(request["percent"],0,100),
                                    delegate { BeforeDispatch(pipe); return true; }));
                                break;
                            case "menu_list":
                                AgentProtocol.Keys(request,"op");
                                if (app==null) throw new LiveFailure("unsupported");
                                reply["commands"]=app.MenuCommands();
                                break;
                            case "menu_invoke":
                                AgentProtocol.Keys(request,"op","command_id");
                                if (app==null) throw new LiveFailure("unsupported");
                                string cmd=AgentProtocol.Text(request["command_id"],32);
                                AgentProtocol.Check(LiveCommon.IsId(cmd));
                                app.InvokeMenu(cmd);
                                break;
                            case "key_targets":
                                AgentProtocol.Keys(request,"op");
                                if (app==null) throw new LiveFailure("unsupported");
                                reply["targets"]=app.ListKeyTargets();
                                break;
                            case "app_key":
                                AgentProtocol.Keys(request,"op","target_id","key","value");
                                if (app==null) throw new LiveFailure("unsupported");
                                string target=AgentProtocol.Text(request["target_id"],32);
                                AgentProtocol.Check(LiveCommon.IsId(target));
                                reply["verified"]=app.AppKey(target,AgentProtocol.Text(request["key"],24),
                                    AgentProtocol.Text(request["value"],LiveCommon.MaxValue));
                                break;
                            case "overview":
                                AgentProtocol.Keys(request,"op","layout","offset");
                                if (app==null) throw new LiveFailure("unsupported");
                                app.Overview(reply,AgentProtocol.Text(request["layout"],8),
                                    AgentProtocol.Number(request["offset"],0,31),app.Confirm);
                                break;
                            case "gesture":
                                AgentProtocol.Keys(request,"op","frame_id","gesture","x","y","to_x","to_y");
                                if (!(surface is NativeSurface)) throw new LiveFailure("unsupported");
                                string key = AgentProtocol.Text(request["frame_id"],32);
                                AgentProtocol.Check(LiveCommon.IsId(key));
                                ((NativeSurface)surface).Gesture(key, AgentProtocol.Text(request["gesture"],16),
                                    AgentProtocol.Number(request["x"],0,4095), AgentProtocol.Number(request["y"],0,4095),
                                    AgentProtocol.Number(request["to_x"],0,4095), AgentProtocol.Number(request["to_y"],0,4095));
                                break;
                            case "scene_frame":
                            case "scene_action":
                            case "action_frame":
                            case "frame":
                                AgentProtocol.Keys(request, "op");
                                string ticket = null;
                                if (name!="frame" && !(surface is NativeSurface)) throw new LiveFailure("unsupported");
                                using (Bitmap frame = name=="action_frame" || name=="scene_action" ?
                                    app.PrepareFrame(out ticket,name=="scene_action",app.Confirm) :
                                    name=="scene_frame" ? app.ReadScene(app.Confirm) :
                                    editor!=null ? editor.Capture(app,app.Confirm) :
                                    app!=null ? app.Capture(app.Confirm) : browser.Capture(()=>BeforeDispatch(pipe)))
                                {
                                    if (ticket != null) reply["frame_id"] = ticket;
                                    reply["width"] = frame.Width;
                                    reply["height"] = frame.Height;
                                    reply["pixels"] = AgentProtocol.PackPixels(frame.Size, frame);
                                }
                                break;
                            default: throw new LiveFailure("unsupported");
                        }
                        Wire.Write(pipe, Wire.Encode(reply), Wire.MaxReply);
                    }
                    catch (LiveFailure error)
                    {
                        if (project) editor.Invalidate();
                        Fail(pipe,editor!=null && error.Code=="pixels" ? new LiveFailure("code_pixels") : error,"result");
                    }
                    catch (Exception error)
                    {
                        if (project) editor.Invalidate();
                        Fail(pipe, error, "result");
                    }
                }
            }
            finally { Interlocked.Exchange(ref finishing, 1); }
        }
    }

    internal sealed partial class RemoteSurface : ILiveSurface
    {
        private readonly IDisposable channel;
        private readonly Func<Map, CancellationToken, Func<bool>, Map> call;
        private readonly Func<bool> alive;
        private readonly bool web, pythonProject;
        private int disposed;
        public bool Valid { get { return Volatile.Read(ref disposed) == 0 && alive(); } }

        internal void InterruptBrowser()
        {
            if (web) ((AgentChannel)channel).Interrupt();
        }

        internal RemoteSurface(string[] pages, IPEndPoint proxy, CancellationToken cancel, bool publicHttps=false, string engine="firefox")
        {
            if (!BrowserEngines.Independent(engine)) throw new LiveFailure("scope");
            var start = new Map { { "op", engine }, { "pages", pages } };
            if (publicHttps) start["publicHttps"]=true;
            if (proxy != null)
            {
                start["loopbackPort"] = proxy.Port;
                start["ipv6"] = proxy.Address.Equals(IPAddress.IPv6Loopback);
            }
            web = true;
            var agent = new AgentChannel(cancel);
            channel = agent;
            alive = () => agent.IsValid;
            call = agent.Call;
            try
            {
                if (engine=="chromium_shell") agent.PrepareShell(cancel);
                Check(call(start, cancel, null));
            }
            catch { Dispose(); throw; }
        }

        internal RemoteSurface(string app, bool canvas, CancellationToken cancel, bool managed = false, bool messages = false,
            int widgets = 0, bool pythonProject = false)
        {
            if (pythonProject) CodeProject.CheckLaunch(app,canvas,managed,messages,widgets);
            this.pythonProject=pythonProject;
            var agent = new AgentChannel(cancel,frameworkMessages:messages);
            channel = agent;
            alive = () => agent.IsValid;
            call = agent.Call;
            try { ApplicationJob.Start(agent, app, canvas, managed, cancel, widgets, pythonProject); }
            catch { Dispose(); throw; }
        }

        internal Map[] Windows()
        {
            var reply = Request(new Map { { "op", "app_windows" } });
            AgentProtocol.Keys(reply, "ok", "windows");
            return WindowList(reply["windows"]);
        }

        private static Map[] WindowList(object data)
        {
            return Array.ConvertAll(AgentProtocol.Items(data, 32), value =>
            {
                var item = value as Map;
                AgentProtocol.Keys(item, "window_id", "number", "primary_process", "title", "selected", "dialog", "enabled");
                AgentProtocol.Number(item["number"],1,Int32.MaxValue);
                AgentProtocol.Flag(item["primary_process"]);
                AgentProtocol.Check(LiveCommon.IsId(item["window_id"] as string));
                AgentProtocol.Text(item["title"], 160);
                AgentProtocol.Flag(item["selected"]);
                AgentProtocol.Flag(item["dialog"]);
                AgentProtocol.Flag(item["enabled"]);
                return item;
            });
        }

        internal void SelectWindow(string ticket,Func<bool> confirm)
        {
            AgentProtocol.Keys(Request(new Map { { "op", "select_app_window" }, { "window_id", ticket } },confirm), "ok");
        }

        internal RemoteSurface(string app, CancellationToken cancel, bool canvas = false, bool messages = false)
        {
            var local = new ApplicationChannel(app, canvas, cancel, messages);
            channel = local;
            alive = () => local.Valid;
            call = local.Exchange;
            try { Check(call(null, cancel, null)); }
            catch { Dispose(); throw; }
        }

        private static Map Check(Map reply)
        {
            if (!Equals(Wire.Field(reply, "ok"), true)) throw new LiveFailure(Wire.Field(reply, "error") as string);
            return reply;
        }

        private Map Request(Map query, Func<bool> confirm=null)
        {
            if (pythonProject)
            {
                var op=Wire.Field(query,"op") as string;
                if (op!="inspect" && op!="frame" && op!="app_windows" && op!="invoke" && op!="set_text")
                    throw new LiveFailure("unsupported");
                if ((op=="invoke" || op=="set_text") && confirm==null) throw new LiveFailure("expired");
            }
            return Check(call(query,CancellationToken.None,confirm));
        }

        // Private, synchronous request for the coordinator only. Both challenges
        // must pass in this exchange. No snapshot can be obtained via Request().
        internal Map ProjectSnapshot(Func<bool> confirm)
        {
            if (!pythonProject) throw new LiveFailure("unsupported");
            if (confirm==null || !Valid) throw new LiveFailure("expired");
            int checks=0;
            var reply=Check(call(new Map {{"op","project_snapshot"}},CancellationToken.None,delegate {
                if (checks>=2 || !confirm()) return false;
                checks++;
                return true;
            }));
            if (checks!=2 || !Valid) throw new LiveFailure("expired");
            AgentProtocol.Keys(reply,"ok","project");
            var project=reply["project"] as Map;
            CodeProject.CheckSnapshot(project);
            return project;
        }

        public Map Inspect(int offset)
        {
            var reply=Request(new Map { { "op", "inspect" }, { "offset", offset } });
            var result=reply["page"] as Map;
            if (pythonProject)
            {
                AgentProtocol.Keys(reply,"ok","page");
                CodeProject.CheckPage(result);
            }
            else if (result.ContainsKey("layout"))
            {
                AgentProtocol.Keys(result, "site", "title", "text", "nextOffset", "truncated", "controls", "layout");
                AgentProtocol.Check(Equals(result["site"],"后台应用"));
                VerifyLayout(result["layout"] as Map,AgentProtocol.Items(result["controls"],LiveCommon.MaxControls).Length);
            }
            else AgentProtocol.Keys(result, "site", "title", "text", "nextOffset", "truncated", "controls");
            AgentProtocol.Text(result["site"], 255);
            AgentProtocol.Text(result["title"], 160);
            AgentProtocol.Text(result["text"], LiveCommon.MaxText);
            AgentProtocol.Flag(result["truncated"]);
            if (result["nextOffset"] != null) AgentProtocol.Number(result["nextOffset"], offset + 1, 500000);
            foreach (object c in AgentProtocol.Items(result["controls"], LiveCommon.MaxControls))
            {
                var item = c as Map;
                if (item!=null && item.ContainsKey("press_candidate"))
                {
                    AgentProtocol.Keys(item,"control_id","action","role","name","value","press_candidate");
                    AgentProtocol.Check(Equals(result["site"],"后台应用") && Equals(item["press_candidate"],true) &&
                        Equals(item["role"],"checkbox") && Equals(item["action"],"invoke"));
                }
                else if (item!=null && item.ContainsKey("requires_scroll"))
                {
                    AgentProtocol.Keys(item,"control_id","action","role","name","value","requires_scroll");
                    AgentProtocol.Check(!Equals(result["site"],"后台应用") && Equals(item["requires_scroll"],true));
                }
                else AgentProtocol.Keys(item, "control_id", "action", "role", "name", "value");
                AgentProtocol.Check(LiveCommon.IsId(item["control_id"] as string) &&
                    (Equals(item["action"], "invoke") || Equals(item["action"], "set_text")));
                AgentProtocol.Text(item["role"], 32);
                AgentProtocol.Text(item["name"], 120);
                AgentProtocol.Text(item["value"], 200);
            }
            return result;
        }

        public void Act(string id, string action, string value)
        {
            if (pythonProject) throw new LiveFailure("unsupported");
            Act(id,action,value,()=>true);
        }

        internal void Act(string id,string action,string value,Func<bool> confirm)
        {
            if (action != "invoke" && action != "set_text" && action!="press") throw new LiveFailure("unsupported");
            var reply=Request(new Map { { "op", action }, { "id", id }, { "value", value } },confirm);
            if (pythonProject) AgentProtocol.Keys(reply,"ok");
        }
        public void Open(int index,Func<bool> confirm=null)
        {
            var reply=Request(new Map { { "op", "open" }, { "index", index } },confirm ?? (()=>true));
            AgentProtocol.Keys(reply,"ok");
        }
        public int Scroll(int percent,Func<bool> confirm=null)
        {
            var reply=Request(new Map { { "op", "scroll" }, { "percent", percent } },confirm ?? (()=>true));
            AgentProtocol.Keys(reply,"ok","position");
            return AgentProtocol.Number(reply["position"],0,100);
        }
        internal void Gesture(string ticket,string kind,int x,int y,int tx,int ty,Func<bool> confirm)
        {
            var result = Request(new Map { { "op", "gesture" }, { "frame_id", ticket }, { "gesture", kind },
                { "x", x }, { "y", y }, { "to_x", tx }, { "to_y", ty } },confirm);
            AgentProtocol.Keys(result,"ok");
        }

        public Bitmap Capture()
        {
            string unused;
            return Picture(false,out unused);
        }

        private Map PictureRequest(Map query,Func<bool> confirm)
        {
            int approvals=0;
            var reply=Request(query,delegate {
                if (!Valid || confirm!=null && !confirm()) return false;
                approvals++;
                return true;
            });
            if (approvals==0 || !Valid) throw new LiveFailure("expired");
            return reply;
        }

        internal Bitmap Picture(bool action, out string ticket,bool canvasOnly=false,Func<bool> confirm=null)
        {
            string mode=canvasOnly ? (action ? "scene_action" : "scene_frame") : (action ? "action_frame" : "frame");
            var result = PictureRequest(new Map { { "op", mode } },confirm);
            ticket = null;
            if (action)
            {
                AgentProtocol.Keys(result,"ok","width","height","pixels","frame_id");
                ticket = AgentProtocol.Text(result["frame_id"],32);
                AgentProtocol.Check(LiveCommon.IsId(ticket));
            }
            else AgentProtocol.Keys(result,"ok","width","height","pixels");
            var size = new Size(AgentProtocol.Number(result["width"], 1, 4096), AgentProtocol.Number(result["height"], 1, 4096));
            if (web && size != new Size(1152, 800)) throw new LiveFailure("pixels");
            return AgentProtocol.UnpackPixels(size, result["pixels"]);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0) channel.Dispose();
        }
    }
}
