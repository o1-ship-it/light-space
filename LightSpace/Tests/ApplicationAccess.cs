using System;
using System.Linq;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal static partial class ApplicationTests
    {
        private static void Denied(Map response, string reason)
        {
            var content = (object[])response["content"];
            var message = (string)((Map)content[0])["text"];
            Check(Equals(Wire.Field(response,"isError"),true) && content.Length == 1 &&
                message.StartsWith(reason+" ",StringComparison.Ordinal), "Expected "+reason+", got "+LiveCommon.Clip(message,100));
        }

        private static void ScopeChecks()
        {
            var proposal = new Map {{"purpose","轻境图形测试"},{"mode","application"},{"one_frame",false},{"require_agent",true},
                {"permissions",new object[]{"view","read","interact","pointer"}},{"duration_minutes",2}};
            Check(Operation.Valid("request_access",proposal),"Gesture proposal");
            foreach (string field in new[]{"one_frame","require_agent"})
            {
                var fewer = new Map(proposal);
                fewer.Remove(field);
                Check(!Operation.Valid("request_access",fewer),"Missing explicit "+field);
            }
            foreach (string mode in new[]{"note","browser","window","lab","reader","files"})
            {
                proposal["mode"] = mode;
                Check(!Operation.Valid("request_access",proposal),"Pointer allowed on "+mode);
            }
            proposal["mode"]="application";
            proposal["one_frame"]=true;
            Check(!Operation.Valid("request_access",proposal),"Single frame should not grant gestures");
            proposal["one_frame"]=false;
            foreach (string key in new[]{"read","interact","view"})
            {
                proposal["permissions"]=new object[]{"view","read","interact","pointer"}.Where(x=>!Equals(x,key)).ToArray();
                Check(!Operation.Valid("request_access",proposal),"Pointer without "+key);
            }
            string id=Guid.NewGuid().ToString("N");
            var op=new Map {{"workspace_id",id},{"frame_id",id},{"gesture","click"},{"x",30},{"y",40},{"to_x",30},{"to_y",40}};
            Check(Operation.Valid("app_pointer",op),"Valid click refused");
            foreach(object x in new object[]{-1,4096,"30",30.0,Int32.MaxValue})
            {
                op["x"]=op["to_x"]=x;
                Check(!Operation.Valid("app_pointer",op),"Unbounded coordinate");
            }
            op["x"]=op["to_x"]=30;
            foreach(string action in new[]{"drag","key","double","sendmessage","MOVE"})
            {
                op["gesture"]=action;
                Check(!Operation.Valid("app_pointer",op),"Accepted invalid action");
            }
            op["gesture"]="drag"; op["to_x"]=31;
            Check(Operation.Valid("app_pointer",op),"Valid drag refused");
            op["hwnd"]=1;
            Check(!Operation.Valid("app_pointer",op),"Raw HWND injection");
            Console.WriteLine("PASS pointer proposal dependencies, mode, numbers, gesture shape, no extra arguments");
        }

        private static void AppMcp()
        {
            ScopeChecks();
            long clock = 1000;
            using (var owner=new Coordinator(()=>Interlocked.Read(ref clock)))
            using (var access=new AccessServer(owner))
            {
                Check(SpinWait.SpinUntil(()=>access.Available,3000),"No local server");
                owner.Start(OptionsFor(ApplicationChannel.Drawing,true));
                var t=owner.State().Space;
                var rights=Rights.Read|Rights.View|Rights.Interact|Rights.Pointer;
                var old=new Connection();
                owner.Invoke(old,"request_access",new Map());
                bool denied=false;
                try { owner.Authorize(old.Code,rights,false); } catch(InvalidOperationException){denied=true;}
                Check(denied,"Manual legacy request gained pointer access");
                owner.Revoke(old.Code);
                using (var watch=new UsageSample.ForegroundCheck(t))
                using (var c=new Client())
                {
                    var request=c.Tool("request_access",new { mode="application", purpose="验证画布与窗口", require_agent=true,
                        permissions=Coordinator.Names(rights), one_frame=false,duration_minutes=2 });
                    string code=(string)request["code"];
                    var where=new {workspace_id=t.Id};
                    var scan=new {workspace_id=t.Id,offset=0};
                    Check(c.ToolCount==34 && !request.ContainsKey("workspace_id"),"Leaked before grant");
                    Denied(c.Raw("list_app_windows",where),"awaiting_approval");
                    denied=false;
                    try {owner.Authorize(code,rights,true);} catch(InvalidOperationException){denied=true;}
                    Check(denied,"Approved pointer for single frame");
                    owner.Authorize(code,Rights.View,true);
                    Denied(c.Raw("list_app_windows",where),"not_granted");
                    var single=c.Tool("capture_workspace",where);
                    Check(!single.ContainsKey("frame_id"),"Single-view leaked an actionable frame");
                    Denied(c.Raw("capture_workspace",where),"not_granted");
                    owner.Authorize(code,Rights.Read,false);
                    var entry=(Map)((object[])c.Tool("list_app_windows",where)["windows"]).Single();
                    Check(!entry.ContainsKey("hwnd") && !entry.ContainsKey("pid") && Equals(entry["selected"],true),"Native id or selection mismatch");
                    var selection=new {workspace_id=t.Id,window_id=(string)entry["window_id"]};
                    owner.Pause(true);
                    Denied(c.Raw("select_app_window",selection),"paused");
                    owner.Pause(false);
                    Denied(c.Raw("select_app_window",selection),"list_required");
                    owner.Authorize(code,rights,false);
                    var resources=c.Tool("list_authorized_resources",where);
                    Check(Equals(resources["executionIdentity"],"light_space_agent") &&
                        ((Map)resources["resources"])["pointer"]!=null,"Identity/scope not surfaced");
                    Func<Map> frame=delegate {
                        Interlocked.Add(ref clock,1020);
                        var reply=c.Tool("capture_workspace",where);
                        Check(LiveCommon.IsId((string)reply["frame_id"]) && ((byte[])reply["png"]).SequenceEqual(t.LastFrame.Png),"Unbound action frame");
                        return reply;
                    };
                    Func<Map,object> drag=reply=>new {workspace_id=t.Id,frame_id=(string)reply["frame_id"],gesture="drag",
                        x=161,y=276,to_x=268,to_y=306};
                    var first=drag(frame());
                    owner.Pause(true); owner.Pause(false);
                    Denied(c.Raw("app_pointer",first),"frame_required");
                    var ticket=drag(frame());
                    c.Tool("app_pointer",ticket);
                    Denied(c.Raw("app_pointer",ticket),"frame_required");
                    var changed=c.Tool("inspect_controls",scan);
                    Check(((string)changed["text"]).Contains("240, 200"),"Delivery without state change");
                    frame();
                    Check(FindNode(t.LastFrame,true).X==268,"MCP returned stale pixels");
                    var open=new {workspace_id=t.Id,control_id=Control(changed,"打开详情 A")};
                    c.Tool("invoke_control",open);
                    var before=drag(frame());
                    var reset=new {workspace_id=t.Id,control_id=Control(c.Tool("inspect_controls",scan),"重置位置")};
                    var list=((object[])c.Tool("list_app_windows",where)["windows"]).Cast<Map>().ToArray();
                    var dialog=new {workspace_id=t.Id,window_id=(string)list.Single(x=>!Equals(x["selected"],true))["window_id"]};
                    c.Tool("select_app_window",dialog);
                    Denied(c.Raw("invoke_control",reset),"inspect_required");
                    Denied(c.Raw("app_pointer",before),"frame_required");
                    Denied(c.Raw("select_app_window",dialog),"list_required");
                    Check(((string)c.Tool("inspect_controls",scan)["text"]).Contains("本进程 · 卡片 A"),"MCP selected the wrong window");
                    foreach(string scope in new[]{"view","read","interact","pointer"})
                    {
                        var stale=drag(frame());
                        c.Tool("revoke_permission",new {workspace_id=t.Id,permission=scope});
                        Check((owner.State().Rights & Rights.Pointer)==0,"Orphan pointer right");
                        Denied(c.Raw("app_pointer",stale),"not_granted");
                        owner.Authorize(code,rights,false);
                        Denied(c.Raw("app_pointer",stale),"frame_required");
                    }
                    UsageSample.Snapshot(Console.Out,t);
                    c.Tool("revoke_permission",new {workspace_id=t.Id,permission="all"});
                    Check(owner.State().Code==null && !String.Join("/",owner.History()).Contains("240, 200"),"Disconnect/log failed");
                }
                owner.Stop("结束图形验收");
                Check(!owner.State().CleanupFailed && !t.Valid,"No verified cleanup");
                Console.WriteLine("PASS real MCP: approval, PNG and frame ID, drag, readback, window change, stale list/control/frame, pause, dependent revoke, cleanup");
            }
        }
    }
}
