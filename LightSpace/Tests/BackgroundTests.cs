using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal static partial class ApplicationTests
    {
        private static Map With(Map original,string key,object value)
        {
            var result=new Map(original);
            result[key]=value;
            return result;
        }

        private static void KeyPolicy()
        {
            var proposal=new Map {{"mode","application"},{"purpose","编辑应用内模拟文字"},
                {"permissions",new object[]{"read","interact","keyboard"}},{"duration_minutes",2},{"require_agent",true}};
            Check(Operation.Valid("request_access",proposal),"Explicit keys rejected");
            foreach(string name in new[]{"require_agent","duration_minutes","purpose","permissions"})
            {
                var less=new Map(proposal); less.Remove(name);
                Check(!Operation.Valid("request_access",less),"Missing "+name);
            }
            foreach(string mode in new[]{"note","reader","browser","window","files","lab"})
                Check(!Operation.Valid("request_access",With(proposal,"mode",mode)),"Keys on "+mode);
            foreach(string[] rights in new[]{new[]{"read","keyboard"},new[]{"keyboard","interact"},
                new[]{"read","interact","keyboard","write"},new[]{"read","interact","keyboard","navigate"}})
                Check(!Operation.Valid("request_access",With(proposal,"permissions",rights)),"Invalid key scope");
            var command=new Map {{"workspace_id","test"},{"target_id",Guid.NewGuid().ToString("N")},{"key","ctrl+a"},{"value",""}};
            Check(Operation.Valid("app_key",command),"Valid key missing");
            foreach(string key in new[]{"ctrl+c","ctrl+v","alt+tab","win+r","alt+f4","vk","f13","shell","insert_text"})
                Check(!Operation.Valid("app_key",With(command,"key",key)),"Unsafe chord "+key);
            Check(!Operation.Valid("app_key",new Map(command){{"hwnd",1}}),"Arbitrary HWND");
            Check(!Operation.Valid("app_key",With(command,"value","x")),"Nonempty chord");
            Console.WriteLine("PASS keyboard proposal, scopes, target shape, no raw messages, system shortcuts or clipboard");
        }

        private static Map EditedTarget(Client c,object where)
        {
            var targets=(object[])c.Tool("list_key_targets",where)["targets"];
            return targets.Cast<Map>().Single(k=>Equals(k["role"],"text"));
        }

        private static void RunDesktopActions(bool agent)
        {
            long now=10000;
            using(var owner=new Coordinator(()=>Interlocked.Read(ref now)))
            using(var server=new AccessServer(owner))
            {
                Check(SpinWait.SpinUntil(()=>server.Available,3000),"No test pipe");
                var options=OptionsFor(ApplicationChannel.Drawing,true);
                options.UseAgent=agent;
                owner.Start(options);
                var t=owner.State().Space;
                Check(t.IsAgent==agent,"Wrong execution identity");
                var rights=Rights.Read|Rights.Interact|Rights.Pointer|Rights.View|Rights.Keyboard;
                var legacy=new Connection();
                owner.Invoke(legacy,"request_access",new Map());
                bool invalid=false;
                try {owner.Authorize(legacy.Code,Rights.Keyboard|Rights.Interact|Rights.Read,false);}
                catch(InvalidOperationException){invalid=true;}
                Check(invalid,"Legacy empty request acquired keys");
                owner.Revoke(legacy.Code);
                using(var watch=new UsageSample.ForegroundCheck(t))
                using(var c=new Client())
                {
                    var ask=c.Tool("request_access",new { purpose="核对模拟画面和输入",mode="application",
                        permissions=Coordinator.Names(rights),require_agent=agent,one_frame=false,duration_minutes=3 });
                    string code=(string)ask["code"];
                    var where=new {workspace_id=t.Id};
                    var tiles=new {workspace_id=t.Id,layout="tiles",offset=0};
                    var scan=new {workspace_id=t.Id,offset=0};
                    Denied(c.Raw("list_key_targets",where),"awaiting_approval");
                    Denied(c.Raw("capture_app_overview",tiles),"awaiting_approval");
                    owner.Authorize(code,Rights.Read|Rights.View,true);
                    Denied(c.Raw("capture_app_overview",tiles),"not_granted");
                    Denied(c.Raw("list_key_targets",where),"not_granted");
                    owner.Authorize(code,Rights.View,false);
                    Denied(c.Raw("capture_app_overview",tiles),"not_granted");
                    owner.Authorize(code,rights,false);
                    var scopes=(Map)c.Tool("list_authorized_resources",where)["resources"];
                    Check(scopes["keyboard"]!=null && Equals(scopes["overview"],true),"Missing visible scopes");
                    var cases=new[]{"move","right_click","double_click","wheel_up","wheel_down","wheel_left","wheel_right"};
                    var feedback=new[]{"移动到","右键","双击","向上滚动","向下滚动","向左滚动","向右滚动"};
                    for(int i=0;i<cases.Length;i++)
                    {
                        Interlocked.Add(ref now,1100);
                        var shot=c.Tool("capture_workspace",where);
                        var point=FindNode(t.LastFrame,i>=3);
                        var action=new {workspace_id=t.Id,frame_id=shot["frame_id"],gesture=cases[i],
                            x=point.X,y=point.Y,to_x=point.X,to_y=point.Y};
                        c.Tool("app_pointer",action);
                        Denied(c.Raw("app_pointer",action),"frame_required");
                        string text=(string)c.Tool("inspect_controls",scan)["text"];
                        Check(text.Split('\n').Any(line=>line.StartsWith(feedback[i],StringComparison.Ordinal)),"No effect: "+cases[i]+" "+text);
                        Console.WriteLine("PASS "+cases[i]+" readback and replay denial");
                    }
                    var drag=t.Capture(true);
                    var start=FindNode(drag,true);
                    int checks=0;
                    Fails(()=>t.Pointer(drag.Ticket,"drag",start.X,start.Y,start.X+96,start.Y+32,()=>++checks<4),"partial");
                    var released=FindNode(t.Capture(),true);
                    Check(checks==4 && released.X==start.X+24 && released.Y==start.Y+8,
                        "Revoked drag did not release at last authorized point: "+released);
                    Fails(()=>t.Pointer(drag.Ticket,"click",start.X,start.Y,start.X,start.Y),"frame_changed");
                    var second=t.Capture(true);
                    checks=0;
                    Fails(()=>t.Pointer(second.Ticket,"double_click",released.X,released.Y,released.X,released.Y,()=>++checks<2),"partial");
                    var afterClick=((string)t.Inspect(0)["text"]).Split('\n');
                    Check(checks==2 && afterClick.Any(line=>line.StartsWith("节点 A")) &&
                        !afterClick.Any(line=>line.StartsWith("双击")),"Double click after revoke");
                    Console.WriteLine("PASS mid-drag and second-click revocation, release at last allowed point, no replay");
                    foreach(string title in new[]{"打开详情 A","打开详情 B"})
                        c.Tool("invoke_control",new {workspace_id=t.Id,control_id=Control(c.Tool("inspect_controls",scan),title)});
                    Check(SpinWait.SpinUntil(()=>t.AppWindows().Length==3,5000),"Companion did not start");
                    Thread.Sleep(350);
                    Interlocked.Add(ref now,1100);
                    var overview=c.Tool("capture_app_overview",tiles);
                    Check(Equals(overview["total"],3) && !overview.ContainsKey("frame_id") &&
                        ((object[])overview["regions"]).Cast<Map>().All(r=>Equals(r["captured"],true)),"Bad overview");
                    var list=((object[])overview["windows"]).Cast<Map>().ToArray();
                    Check(list.Single(w=>Equals(w["selected"],true))["title"].ToString().Contains("工作台"),"Selection changed");
                    foreach(var row in list) Check(!row.ContainsKey("hwnd") && !row.ContainsKey("pid"),"Handle leaked");
                    Denied(c.Raw("capture_app_overview",tiles),"rate_limit");
                    Interlocked.Add(ref now,1100);
                    var stack=c.Tool("capture_app_overview",new {workspace_id=t.Id,layout="stack",offset=0});
                    Check(((object[])stack["regions"]).Length==3 && ((byte[])stack["png"]).Length>1000 &&
                        !((byte[])stack["png"]).SequenceEqual((byte[])overview["png"]),"Missing stacked frame");
                    Func<Map,object> choose=map=>new {workspace_id=t.Id,window_id=((object[])map["windows"]).Cast<Map>()
                        .Single(w=>Equals(w["primary_process"],false))["window_id"]};
                    Denied(c.Raw("select_app_window",choose(overview)),"window_id");
                    Interlocked.Add(ref now,1100);
                    c.Tool("select_app_window",choose(c.Tool("capture_app_overview",tiles)));
                    Check(((string)c.Tool("inspect_controls",scan)["text"]).Contains("卡片 B"),"Wrong window");
                    Console.WriteLine("PASS tiled and stacked task-only overview, unchanged selection, single-frame denial, stale token, child selection");
                    Func<Map,string,string,object> key=(m,k,v)=>new {workspace_id=t.Id,target_id=m["target_id"],key=k,value=v};
                    var before=key(EditedTarget(c,where),"ctrl+a","");
                    owner.Pause(true);
                    Denied(c.Raw("app_key",before),"paused");
                    owner.Pause(false);
                    Denied(c.Raw("app_key",before),"keys_required");
                    EditedTarget(c,where);
                    Denied(c.Raw("app_key",before),"key_target");
                    foreach(string scope in new[]{"interact","keyboard","read"})
                    {
                        object stale=key(EditedTarget(c,where),"ctrl+a","");
                        c.Tool("revoke_permission",new {workspace_id=t.Id,permission=scope});
                        Check((owner.State().Rights&Rights.Keyboard)==0,"Dependent key grant survived");
                        Denied(c.Raw("app_key",stale),"not_granted");
                        owner.Authorize(code,rights,false);
                        Denied(c.Raw("app_key",stale),"keys_required");
                    }
                    owner.Authorize(code,Rights.Read|Rights.Interact|Rights.Keyboard,false);
                    Denied(c.Raw("capture_workspace",where),"not_granted");
                    Action<string,string> send=(k,v)=>{
                        var op=key(EditedTarget(c,where),k,v);
                        var result=c.Tool("app_key",op);
                        Check(Equals(result["verified"],true),"Unverified edit");
                        Denied(c.Raw("app_key",op),"keys_required");
                    };
                    send("ctrl+a","");
                    send("insert_text","轻境A🌙");
                    send("backspace","");
                    send("left","");
                    send("insert_text","测试");
                    send("ctrl+home","");
                    send("delete","");
                    send("ctrl+end","");
                    send("insert_text","B");
                    send("shift+home","");
                    var last=EditedTarget(c,where);
                    Check(Equals(last["selection_start"],0) && Equals(last["selection_end"],5) &&
                        Equals(last["preview"],"境测试AB"),"Unicode/selection failed");
                    string id=(string)last["target_id"];
                    Fails(()=>t.AppKey(id,"insert_text","不应写入",()=>false),"expired");
                    Check(Equals(EditedTarget(c,where)["preview"],"境测试AB"),"Unapproved mutation");
                    send("ctrl+end","");
                    string editTicket=(string)EditedTarget(c,where)["target_id"];
                    checks=0;
                    Fails(()=>t.AppKey(editTicket,"backspace","",()=>++checks<3),"partial");
                    var unchanged=EditedTarget(c,where);
                    Check(checks==3 && Equals(unchanged["preview"],"境测试AB") && Equals(unchanged["selection_start"],4),
                        "Edit continued after selection revoke");
                    c.Tool("invoke_control",new {workspace_id=t.Id,control_id=Control(c.Tool("inspect_controls",scan),"确认名称")});
                    Check(((string)c.Tool("inspect_controls",scan)["text"]).Contains("已确认 · 境测试AB"),"Edit not verified");
                    Check(!String.Join("/",owner.History()).Contains("境测试AB"),"Content retained in log");
                    c.Tool("revoke_permission",new {workspace_id=t.Id,permission="all"});
                    Console.WriteLine("PASS scoped Unicode edits, selection, pause, single-use, stale target, revoke, last-moment denial and readback");
                }
                owner.Stop("结束后台操作测试");
                Check(!owner.State().CleanupFailed && !t.Valid,"Cleanup failed");
            }
        }

        private static void ExternalEditor()
        {
            var account=AgentIdentity.Load();
            using(var tree=new AgentFolder(account.Sid,Guid.NewGuid(),Guid.NewGuid(),true))
            {
                string path=Path.Combine(tree.Root,"FixtureEditor.exe");
                File.Copy(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"FixtureEditor.exe"),path);
                ApplicationImage image;
                ApplicationChannel.CheckProgram(path,out image,true);
                foreach(bool agent in new[]{true,false})
                using(var owner=new Coordinator())
                using(var server=new AccessServer(owner))
                {
                    Check(SpinWait.SpinUntil(()=>server.Available,3000),"Missing editor server");
                    var o=OptionsFor(path);
                    o.UseAgent=agent;
                    o.ProgramDigest=image.Fingerprint;
                    owner.Start(o);
                    var task=owner.State().Space;
                    Check(task.IsAgent==agent,"Editor identity mismatch");
                    var report=ApplicationCheck.Measure(task);
                    Check(report.HasMenu && report.HasKeys && report.Menu.Contains("3 项") && report.Keys.Contains("原生编辑框 1 个") &&
                        report.Controls.Contains("有位置示意") && task.Revision==0,"Unexpected action capability probe");
                    using(var watch=new UsageSample.ForegroundCheck(task))
                    using(var c=new Client())
                    {
                        var rights=Rights.Read|Rights.Interact|Rights.Keyboard|Rights.Menu;
                        var request=c.Tool("request_access",new {mode="application",purpose="在外部程序核对选项和菜单",
                            permissions=Coordinator.Names(rights),require_agent=agent,duration_minutes=3});
                        var where=new {workspace_id=task.Id};
                        string code=(string)request["code"];
                        owner.Authorize(code,rights & ~Rights.Menu,false);
                        Denied(c.Raw("list_app_commands",where),"not_granted");
                        var edit=EditedTarget(c,where);
                        Check((int)edit["width"]>0 && (int)edit["height"]>0 && (int)edit["x"]>=0 && (int)edit["y"]>=0,
                            "No relative key location");
                        Check(!Wire.Encode(edit).Contains("NO-EXPORT") && Equals(edit["preview"],"装配\r\n核对"),"Masked or foreign key target");
                        c.Tool("app_key",new {workspace_id=task.Id,target_id=edit["target_id"],key="ctrl+end",value=""});
                        edit=EditedTarget(c,where);
                        c.Tool("app_key",new {workspace_id=task.Id,target_id=edit["target_id"],key="enter",value=""});
                        edit=EditedTarget(c,where);
                        c.Tool("app_key",new {workspace_id=task.Id,target_id=edit["target_id"],key="insert_text",value="验收文本"});
                        var nav=((object[])c.Tool("list_key_targets",where)["targets"]).Cast<Map>().Single(m=>Equals(m["role"],"navigation"));
                        var dispatch=c.Tool("app_key",new {workspace_id=task.Id,target_id=nav["target_id"],key="down",value=""});
                        Check(!Equals(dispatch["verified"],true) && ((string)task.Inspect(0)["text"]).Contains("已选 蓝色"),"List key effect not observed");
                        owner.Authorize(code,rights,false);
                        Func<Map[]> menus=()=>((object[])c.Tool("list_app_commands",where)["commands"]).Cast<Map>().ToArray();
                        Func<Map[],object> preview=items=>new {workspace_id=task.Id,command_id=items.First()["command_id"]};
                        var commands=menus();
                        Check(commands.Length==3 && ((string)commands[0]["label"]).Contains("预览") &&
                            !Wire.Encode(commands).Contains("禁用项") && !Wire.Encode(commands).Contains("不应列出"),
                            "Disabled, nested or missing menu: "+Wire.Encode(commands));
                        int approval=0;
                        Fails(()=>task.InvokeMenu((string)commands[0]["command_id"],()=>++approval<2),"expired");
                        Check(approval==2 && !((string)task.Inspect(0)["text"]).Contains("结果 蓝色"),"Command after revoke");
                        var prev=preview(commands);
                        menus();
                        Denied(c.Raw("invoke_app_command",prev),"menu");
                        var command=preview(menus());
                        owner.Pause(true); owner.Pause(false);
                        Denied(c.Raw("invoke_app_command",command),"commands_required");
                        command=preview(menus());
                        c.Tool("revoke_permission",new {workspace_id=task.Id,permission="interact"});
                        Denied(c.Raw("invoke_app_command",command),"not_granted");
                        Check((owner.State().Rights&(Rights.Menu|Rights.Keyboard))==0,"Stale dependent rights");
                        owner.Authorize(code,rights,false);
                        Denied(c.Raw("invoke_app_command",command),"commands_required");
                        command=preview(menus());
                        var queued=c.Tool("invoke_app_command",command);
                        Check(Equals(queued["queued"],true) && Equals(queued["verified"],false),"False command acknowledgement");
                        Denied(c.Raw("invoke_app_command",command),"commands_required");
                        Check(SpinWait.SpinUntil(()=>((string)task.Inspect(0)["text"]).Contains("结果 蓝色 · 装配") &&
                            ((string)task.Inspect(0)["text"]).Contains("验收文本"),3000),"Missing actual app outcome");
                        var turnOff=menus().Single(m=>((string)m["label"]).Contains("禁用预览"));
                        c.Tool("invoke_app_command",new {workspace_id=task.Id,command_id=turnOff["command_id"]});
                        Check(SpinWait.SpinUntil(()=>((string)task.Inspect(0)["text"]).Contains("命令已禁用"),3000),"Could not disable");
                        Check(menus().Length==2,"No refresh after disabled");
                        var scan=new {workspace_id=task.Id,offset=0};
                        Func<Map,bool,Map> duplicate=(snapshot,right)=>{
                            var rows=((object[])snapshot["controls"]).Cast<Map>().ToArray();
                            var layout=(Map)snapshot["layout"];
                            var refs=((object[])layout["regions"]).Cast<Map>().Where(r=>
                                Equals(rows[(int)r["index"]]["name"],"定位")).OrderBy(r=>(int)r["x"]).ToArray();
                            Check(refs.Length==2 && (int)refs[0]["x"]<(int)refs[1]["x"] && (int)refs[0]["x"]>=0 &&
                                !snapshot.ContainsKey("frame_id") && !snapshot.ContainsKey("image"),
                                "Control layout mixed pixels or missed duplicate button");
                            return rows[(int)refs[right?1:0]["index"]];
                        };
                        var controls=c.Tool("inspect_controls",scan);
                        var first=duplicate(controls,false);
                        c.Tool("invoke_control",new {workspace_id=task.Id,control_id=first["control_id"]});
                        controls=c.Tool("inspect_controls",scan);
                        Check(((string)controls["text"]).Contains("左侧生效"),"Wrong first duplicate");
                        var old=duplicate(controls,true);
                        Thread.Sleep(2120);
                        Denied(c.Raw("invoke_control",new {workspace_id=task.Id,control_id=old["control_id"]}),"stale");
                        controls=c.Tool("inspect_controls",scan);
                        Check(((string)controls["text"]).Contains("位置已更新"),"Moved control was invoked");
                        var second=duplicate(controls,true);
                        c.Tool("invoke_control",new {workspace_id=task.Id,control_id=second["control_id"]});
                        Check(((string)c.Tool("inspect_controls",scan)["text"]).Contains("右侧生效"),"Wrong second duplicate");
                        Console.WriteLine("PASS same-name buttons by relative layout, changed position rejected, no frame permission");
                        c.Tool("revoke_permission",new {workspace_id=task.Id,permission="all"});
                        Console.WriteLine("PASS "+task.ExecutionIdentity+" external EXE via MCP, multiline edit, masked exclusion, native list navigation, enabled menu filtering, replay, revoke, outcome read without images");
                    }
                    owner.Stop("结束外部编辑器");
                    Check(!owner.State().CleanupFailed && !task.Valid,"Editor cleanup");
                }
            }
        }

        internal static int Catalog()
        {
            string session="LightSpace-Session-"+Guid.NewGuid().ToString("N");
            Check(AppLibrary.IsSessionDirectory(session) && !AppLibrary.IsSessionDirectory("LightSpace-Session-") &&
                !AppLibrary.IsSessionDirectory(session+"old") && !AppLibrary.IsSessionDirectory("LightSpace-0.9.0") &&
                !AppLibrary.IsSessionDirectory("LightSpace-Session-"+Guid.Empty.ToString("N")),"Session catalog isolation");
            var account=AgentIdentity.Load();
            using(var tree=new AgentFolder(account.Sid,Guid.NewGuid(),Guid.NewGuid(),true))
            using(var owner=new Coordinator())
            using(var server=new AccessServer(owner))
            {
                Check(SpinWait.SpinUntil(()=>server.Available,3000),"No catalog server");
                const string alias="示例编辑器";
                string path=Path.Combine(tree.Root,"FixtureEditor.exe");
                string origin=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"FixtureEditor.exe");
                File.Copy(origin,path);
                ApplicationImage image;
                ApplicationChannel.CheckProgram(path,out image,true);
                var store=new AppLibrary(Path.Combine(tree.Root,"test.library"));
                store.Add(new AppEntry(alias,path,image.Fingerprint));
                var item=store.Lookup(alias);
                using(var c=new Client())
                {
                    var request=c.Tool("request_access",new {mode="application",purpose="打开实验编辑器",
                        app_name=alias,prepare=true,require_agent=true,permissions=new[]{"read"},duration_minutes=3});
                    string code=(string)request["code"];
                    Check(owner.State().Space==null && !Wire.Encode(request).Contains("FixtureEditor"),"Leaked path");
                    File.AppendAllText(path,"MODIFIED");
                    bool refused=false;
                    try {owner.Start(item.Launch(owner.State().Request),code);}
                    catch(LiveFailure error) {refused=error.Code=="image_changed";}
                    Check(refused && owner.State().Space==null && !owner.State().Approved,"Changed binary launched");
                    File.Copy(origin,path,true);
                    owner.Start(item.Launch(owner.State().Request),code);
                    var state=c.Tool("get_workspace_status",new{mode="application"});
                    string id=(string)state["workspace_id"];
                    var t=owner.State().Space;
                    Check(t.IsAgent && t.Id==id && t.Valid && owner.State().Rights==Rights.Read,"Wrong grant");
                    using(var watch=new UsageSample.ForegroundCheck(t))
                    {
                        var where=new{workspace_id=id};
                        var scan=new{workspace_id=id,offset=0};
                        var stored=(string)c.Tool("inspect_controls",scan)["text"];
                        Check(stored.Contains("装配") && !stored.Contains("NO-EXPORT"),"Bad initial text");
                        Denied(c.Raw("capture_workspace",where),"not_granted");
                        var more=c.Tool("request_access",new{mode="application",purpose="编辑测试记录",
                            workspace_id=id,require_agent=true,permissions=new[]{"read","interact","keyboard"},duration_minutes=5});
                        Denied(c.Raw("inspect_controls",scan),"awaiting_approval");
                        owner.Authorize((string)more["code"],Rights.Read|Rights.Interact|Rights.Keyboard,false);
                        Check(owner.State().Space==t && owner.State().PairSeconds<=180,"Restarted or renewed");
                        var select=EditedTarget(c,where);
                        c.Tool("app_key",new{workspace_id=id,target_id=select["target_id"],key="ctrl+a",value=""});
                        var insert=EditedTarget(c,where);
                        c.Tool("app_key",new{workspace_id=id,target_id=insert["target_id"],key="insert_text",value="已按指令完成"});
                        Check(((string)c.Tool("inspect_controls",scan)["text"]).Contains("已按指令完成"),"Edit absent");
                        Denied(c.Raw("list_app_commands",where),"not_granted");
                        c.Tool("revoke_permission",new{workspace_id=id,permission="all"});
                    }
                    owner.Stop("结束应用库验收");
                    Check(!owner.State().CleanupFailed && !t.Valid,"Application cleanup failed");
                }
                store.Remove(alias);
                Check(store.Lookup(alias)==null,"Stale catalog entry after removal");
                Console.WriteLine("PASS external app by name via MCP: binary mismatch refused, one launch approval, only read, add keys, edit readback, menu/PNG denied, revoke and remove");
            }
            return 0;
        }

        internal static int Background()
        {
            KeyPolicy();
            ExternalEditor();
            foreach(bool agent in new[]{true,false})
            {
                Console.WriteLine("Testing "+(agent?"independent user":"current user")+" on isolated desktop");
                RunDesktopActions(agent);
            }
            return 0;
        }
    }
}
