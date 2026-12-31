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
        // These fixtures supply a valid image on the first attempt. One
        // confirmation precedes the comparison, before the down and moves.
        private const int CrossPictureChecks=1;

        private static Point InputOrigin(Frame frame)
        {
            using (var stream=new MemoryStream(frame.Png))
            using (var image=new Bitmap(stream))
                for (int y=0;y<image.Height;y++)
                    for (int x=0;x<image.Width;x++)
                        if ((image.GetPixel(x,y).ToArgb()&0xffffff)==0x105c7f) return new Point(x-20,y-125);
            throw new Exception("No source panel");
        }

        private static void InputCase(string path,bool independent)
        {
            long now=1000;
            using(var owner=new Coordinator(()=>Interlocked.Read(ref now)))
            using(var server=new AccessServer(owner))
            {
                Check(SpinWait.SpinUntil(()=>server.Available,3000),"No test connector");
                var options=OptionsFor(path,true);
                options.ManagedDrawing=options.UseAgent=independent;
                ApplicationImage image;
                ApplicationChannel.CheckProgram(path,out image,true);
                options.ProgramDigest=image.Fingerprint;
                owner.Start(options);
                var t=owner.State().Space;
                Check(t.IsAgent==independent,"Unexpected execution identity");
                using(var watch=new UsageSample.ForegroundCheck(t))
                using(var c=new Client())
                {
                    var rights=Rights.Read|Rights.Interact|Rights.Keyboard|Rights.View|Rights.Pointer|Rights.Menu;
                    var request=c.Tool("request_access",new {mode="application",purpose="后台输入和布局测试",
                        permissions=Coordinator.Names(rights),require_agent=independent,duration_minutes=5,one_frame=false});
                    string code=(string)request["code"];
                    owner.Authorize(code,rights & ~Rights.Menu,false);
                    var where=new {workspace_id=t.Id};
                    var scan=new {workspace_id=t.Id,offset=0};
                    Func<string,string,Map> key=(k,v)=>{
                        var target=EditedTarget(c,where);
                        Check(((object[])target["keys"]).Contains(k),"Missing "+k);
                        var action=new {workspace_id=t.Id,target_id=target["target_id"],key=k,value=v};
                        var reply=c.Tool("app_key",action);
                        Check(Equals(reply["verified"],true),"Missing edit verification");
                        Denied(c.Raw("app_key",action),"keys_required");
                        return EditedTarget(c,where);
                    };
                    Action<string,int,int> selection=(k,a,b)=>{
                        var r=key(k,"");
                        Check(Equals(r["selection_start"],a)&&Equals(r["selection_end"],b),
                            "Bad "+k+" selection "+Wire.Encode(r));
                    };
                    selection("ctrl+home",0,0);
                    selection("ctrl+right",6,6);
                    selection("ctrl+shift+right",6,11);
                    selection("shift+right",6,12);
                    selection("ctrl+shift+home",0,12);
                    selection("ctrl+shift+end",0,16);
                    selection("ctrl+end",16,16);
                    selection("shift+left",14,16);
                    selection("left",14,14);
                    selection("ctrl+left",11,11);
                    selection("ctrl+shift+left",6,11);
                    selection("right",11,11);
                    Check(Equals(key("ctrl+delete","")["preview"],"alpha one\r\n🌙"),"Ctrl+Delete left bad text");
                    Check(Equals(key("ctrl+backspace","")["preview"],"alpha 🌙"),"Ctrl+Backspace left bad text");
                    Denied(c.Raw("list_app_commands",where),"not_granted");
                    owner.Authorize(code,rights,false);
                    var list=((object[])c.Tool("list_app_commands",where)["commands"]).Cast<Map>().ToArray();
                    Check(list.Length==1 && Equals(list[0]["shortcut"],"ctrl+s"),"Missing shortcut "+Wire.Encode(list));
                    var menu=new {workspace_id=t.Id,command_id=list[0]["command_id"]};
                    c.Tool("invoke_app_command",menu);
                    Check(SpinWait.SpinUntil(()=>((string)t.Inspect(0)["text"]).Contains("已保存 alpha 🌙"),3000),
                        "Shortcut command effect not observed");
                    Console.WriteLine("PASS "+t.ExecutionIdentity+" 10 extra chords, Unicode, selection, delete, replay, denied menu, Ctrl+S hint, saved label");

                    var frame=t.Capture(true);
                    var p=InputOrigin(frame);
                    int x=p.X+80,y=p.Y+160,u=p.X+480;
                    Fails(()=>t.Pointer(frame.Ticket,"drag",x,y,u,y),"point");
                    frame=t.Capture(true);
                    Fails(()=>t.Pointer(frame.Ticket,"drag_across",x,y,x+50,y),"point");
                    frame=t.Capture(true);
                    Fails(()=>t.Pointer(frame.Ticket,"drag_across",x,p.Y+220,u,p.Y+220),"point");
                    Check(((string)t.Inspect(0)["text"]).Contains("已保存 alpha"),"Blocked drag reached source");
                    foreach (int stop in new[]{4,9,10})
                    {
                        frame=t.Capture(true);
                        int decisions=0;
                        Fails(()=>t.Pointer(frame.Ticket,"drag_across",x,y,u,y,
                            ()=>++decisions<CrossPictureChecks+stop),"partial");
                        string stopped=(string)t.Inspect(0)["text"];
                        string expected=stop==4 ? "中止 2 160 35" : stop==9 ? "中止 7 260 35" : "中止 8 260 35";
                        using(var stream=new MemoryStream(t.Capture().Png))
                        using(var bmp=new Bitmap(stream))
                            Check(decisions==CrossPictureChecks+stop && stopped.Contains(expected) &&
                                !stopped.Contains("抵达") && (bmp.GetPixel(u,y).ToArgb()&0xffffff)==0xb3741d,
                                "Interrupted drag committed a drop or missed release "+decisions+" "+stopped);
                        Fails(()=>t.Pointer(frame.Ticket,"drag_across",x,y,u,y),"frame_changed");
                        Console.WriteLine("PASS "+t.ExecutionIdentity+" interrupted cross @"+stop+
                            " partial, source released, destination unchanged, "+expected);
                    }
                    Interlocked.Add(ref now,1500);
                    string id=(string)c.Tool("capture_workspace",where)["frame_id"];
                    var drag=new {workspace_id=t.Id,frame_id=id,gesture="drag_across",x=x,y=y,to_x=u,to_y=y};
                    c.Tool("app_pointer",drag);
                    Denied(c.Raw("app_pointer",drag),"frame_required");
                    var text=(string)c.Tool("inspect_controls",scan)["text"];
                    Check(text.Contains("抵达 8 460 35"),"No destination effect "+text);
                    using(var stream=new MemoryStream(t.Capture().Png))
                    using(var bmp=new Bitmap(stream))
                        Check((bmp.GetPixel(u,y).ToArgb()&0xffffff)==0x0c8656,"Destination pixels did not change");
                    Console.WriteLine("PASS "+t.ExecutionIdentity+" cross-control drag coordinates and pixels, revocation, replay, masked path refusal");
                    Press(t,"展开卡片");
                    if (!SpinWait.SpinUntil(()=>t.AppWindows().Length==8,5000))
                        throw new InvalidOperationException("Missing windows: "+Wire.Encode(t.AppWindows())+" "+t.Inspect(0)["text"]);
                    Thread.Sleep(260);
                    Interlocked.Add(ref now,1500);
                    var desktop=c.Tool("capture_app_overview",new {workspace_id=t.Id,layout="desktop",offset=0});
                    var windows=((object[])desktop["windows"]).Cast<Map>().ToArray();
                    var regions=((object[])desktop["regions"]).Cast<Map>().ToArray();
                    Check(Equals(desktop["total"],8) && windows.Length==8 && regions.Length==8 &&
                        windows.Single(w=>Equals(w["selected"],true))["title"].ToString()=="编辑任务" &&
                        !desktop.ContainsKey("frame_id") && regions.All(z=>Equals(z["captured"],true)),
                        "Missing or changed selection on desktop");
                    using(var stream=new MemoryStream((byte[])desktop["png"]))
                    using(var bmp=new Bitmap(stream))
                    {
                        for (int i=0;i<7;i++)
                        {
                            int index=Array.FindIndex(windows,w=>Equals(w["title"],"并排图 "+(i+1)));
                            var r=regions[index];
                            int bx=(int)r["x"]+(int)r["width"]/2;
                            int by=(int)r["y"]+(int)r["height"]/2;
                            var color=bmp.GetPixel(bx,by);
                            Check(color.R==32+i*10 && color.G==92 && color.B==127,"Wrong layer "+i+" "+color);
                        }
                    }
                    Interlocked.Add(ref now,1500);
                    var stack=c.Tool("capture_app_overview",new {workspace_id=t.Id,layout="stack",offset=0});
                    Check(((object[])stack["windows"]).Length==6 && Equals(stack["nextOffset"],6),"Legacy stack paging");
                    Press(t,"空白覆盖");
                    Check(SpinWait.SpinUntil(()=>t.AppWindows().Length==9,5000),"Missing cover");
                    Thread.Sleep(180);
                    Interlocked.Add(ref now,1500);
                    var covered=c.Tool("capture_app_overview",new {workspace_id=t.Id,layout="desktop",offset=0});
                    var more=((object[])covered["windows"]).Cast<Map>().ToArray();
                    var masks=((object[])covered["regions"]).Cast<Map>().ToArray();
                    int indexBlank=Array.FindIndex(more,w=>Equals(w["title"],"空白"));
                    int indexCard=Array.FindIndex(more,w=>Equals(w["title"],"并排图 1"));
                    Check(indexBlank>=0 && indexCard>=0 && Equals(masks[indexBlank]["captured"],false) &&
                        Equals(masks[indexCard]["captured"],true),"Missing frame not labelled");
                    if (indexBlank<indexCard)
                    {
                        var r=masks[indexBlank];
                        using(var stream=new MemoryStream((byte[])covered["png"]))
                        using(var bmp=new Bitmap(stream))
                        {
                            var color=bmp.GetPixel((int)r["x"]+(int)r["width"]/2,(int)r["y"]+(int)r["height"]/2);
                            Check((color.ToArgb()&0xffffff)==0xf5f5f5,"Missing front layer exposed covered card "+color);
                        }
                    }
                    c.Tool("revoke_permission",new {workspace_id=t.Id,permission="all"});
                    Console.WriteLine("PASS "+t.ExecutionIdentity+" eight windows in desktop, seven independent marker colors, legacy stack pages, labelled missing frame");
                }
                owner.Stop("结束后台输入验证");
                Check(!t.Valid && !owner.State().CleanupFailed,"Unclean exit");
            }
        }

        private static string ReceiveAck(string ack,string action)
        {
            // The fixture publishes by rename. The file can be visible before
            // the last handle used to rename it is closed.
            string value=null;
            Check(SpinWait.SpinUntil(delegate {
                try
                {
                    if (value==null) value=File.ReadAllText(ack);
                    File.Delete(ack);
                    return true;
                }
                catch (IOException) { return false; }
            },2000),"Missing acknowledgement "+action);
            return value;
        }

        private static string GuardSignal(string home,string action)
        {
            string ack=Path.Combine(home,action+".ack");
            File.WriteAllText(Path.Combine(home,action+".request"),"");
            string data=ReceiveAck(ack,action);
            Check(data!="recreated" && (action=="status" || action=="records" || action=="menuState" || data=="ok"),
                "Fixture mutation failed or changed handle in "+action);
            return data;
        }

        private static void DocumentGuards(Workspace app,Func<string,string> change)
        {
            foreach(string prefix in new[]{"doc","suffix"})
            foreach(string action in new[]{"set_text","invoke","key","menu"})
            {
                change("reset");
                change(prefix+"A");
                int checks=0;
                Func<bool> confirm=delegate {
                    if (++checks==2) change(prefix+"B");
                    return true;
                };
                string refusal="stale";
                Action attempt;
                if (action=="key")
                {
                    string id=(string)app.KeyTargets().Single(t=>Equals(t["role"],"text"))["target_id"];
                    refusal="key_target";
                    attempt=()=>app.AppKey(id,"insert_text","verified",confirm);
                }
                else if (action=="menu")
                {
                    string id=(string)app.MenuCommands().Single()["command_id"];
                    refusal="menu";
                    attempt=()=>app.InvokeMenu(id,confirm);
                }
                else
                {
                    var page=app.Inspect(0);
                    Check(Equals(page["title"],prefix=="doc" ? "Record A" : new string('x',160)),
                        "Document display title was not clipped");
                    string id=Control(page,action=="invoke" ? "Guard action" : null);
                    attempt=()=>app.Act(id,action,action=="invoke" ? "" : "verified",confirm);
                }
                Fails(attempt,refusal);
                string state=change("records");
                Check(checks==2 && state=="1 0 0 0 0 initial initial","Wrong document changed "+state);
                change(prefix+"A");
                Fails(attempt,refusal);
                Check(checks==2 && change("records")=="0 0 0 0 0 initial initial",
                    "Old document ticket became reusable");
                Console.WriteLine("PASS document {0} {1}, stale after second confirmation, A/B writes and saves zero",prefix,action);
            }
            change("reset");
            change("suffixA");
            app.Act(Control(app.Inspect(0),null),"set_text","verified");
            Press(app,"Guard action");
            Check(change("records")=="0 1 0 1 0 written initial","Stable A edit or save did not reach A");
            Console.WriteLine("PASS stable long document A written and saved exactly once, B unchanged");
            change("reset");
        }

        private static void MenuGuards(Workspace app,Func<string,string> change)
        {
            int failures=0;
            foreach (string action in new[]{"menuText","menuRaw","menuParent","menuPath",
                "menuMnemonic","menuShortcut","menuSuffix","denied","stable"})
            {
                change("reset");
                change("menuStart");
                var commands=app.MenuCommands();
                Check(commands.Length==2,"Missing native menu controls");
                var save=commands.Single(c=>((string)c["label"]).Contains("&Save A"));
                Check(Equals(save["shortcut"],"ctrl+s"),"Missing original shortcut");
                int checks=0;
                Func<bool> confirm=delegate {
                    if (++checks==2)
                    {
                        if (action=="denied") return false;
                        if (action!="stable") change(action);
                    }
                    return true;
                };
                string result="queued";
                try { app.InvokeMenu((string)save["command_id"],confirm); }
                catch (LiveFailure ex) { result=ex.Code; }
                string received=change("menuState");
                // Restore before replay and do not list again until both
                // original tokens have been challenged.
                change("menuRestore");
                foreach (var row in commands)
                    Fails(()=>app.InvokeMenu((string)row["command_id"],confirm),"menu");
                bool stable=action=="stable";
                string expected=stable ? "queued" : action=="denied" ? "expired" : "menu";
                string replay=change("menuState"), records=change("records");
                bool ok=checks==2 && result==expected && received==(stable ? "1 0" : "0 0") &&
                    replay==received && records==(stable ? "0 0 0 1 0 initial initial" : "0 0 0 0 0 initial initial");
                if (action=="menuMnemonic" || action=="menuShortcut" || action=="menuSuffix")
                {
                    change(action);
                    int listed=app.MenuCommands().Length;
                    ok=ok && listed==0;
                    Console.WriteLine("Native {0} ambiguous commands listed={1}",action,listed);
                }
                if (!ok) failures++;
                Console.WriteLine("{0} native {1}, confirms={2}, outcome={3}, WM_COMMAND A/B={4}, old tokens refused",
                    ok ? "PASS" : "FAIL",action,checks,result,received);
            }
            change("menuLiteral");
            Check(app.MenuCommands().Length==2,"Escaped ampersand lost its literal meaning");
            Check(failures==0,"Unexpected native menu outcomes "+failures);
            Console.WriteLine("PASS native menu literal ampersand remains distinct");
        }

        private static void NativeGuards(string path,string home)
        {
            File.WriteAllText(Path.Combine(home,"native-guards.flag"),"");
            using(var app=new Workspace(OptionsFor(path)))
            using(var watch=new UsageSample.ForegroundCheck(app))
            {
                Check(app.IsAgent && SpinWait.SpinUntil(()=>app.AppWindows().Length==2,3000),
                    "Missing independent native guard windows");
                Func<string,string> change=action=>GuardSignal(home,action);
                int failures=0;
                foreach(string action in new[]{"mask","lock","change","caption","after"})
                {
                    change("reset");
                    bool button=action=="caption";
                    string id=Control(app.Inspect(0),button ? "Guard action" : null);
                    int checks=0;
                    string result="delivered";
                    Action attempt=()=>app.Act(id,button ? "invoke" : "set_text",button ? "" : "verified",()=>{
                        if (++checks==2) change(action);
                        return true;
                    });
                    try { attempt(); }
                    catch(LiveFailure ex) { result=ex.Code; }
                    string state=change("status");
                    string expected=action=="after" ? "1 0 0 written" :
                        action=="change" ? "0 0 0 changed" : "0 0 0 initial";
                    bool ok=checks==2 && result==(action=="after" ? "result" : "stale") && state==expected;
                    if (!ok) failures++;
                    Console.WriteLine("{0} native {1}, confirms={2}, outcome={3}, writes/masked reads/clicks/content={4}",
                        ok ? "PASS" : "FAIL",action,checks,result,state);
                    Fails(attempt,"stale");
                }
                change("reset");
                app.Act(Control(app.Inspect(0),null),"set_text","verified");
                Press(app,"Guard action");
                Check(change("status")=="1 0 1 written","Expected a single verified native edit and invocation");
                Console.WriteLine("PASS native edit and button delivered once each");
                DocumentGuards(app,change);
                MenuGuards(app,change);
                change("reset");

                foreach(string action in new[]{"short","longBefore","longDuring"})
                {
                    bool before=action=="longBefore";
                    if (action!="short") change("longA");
                    var item=app.AppWindows().Single(r=>Equals(r["selected"],false));
                    Check(Equals(item["title"],action=="short" ? "Card A" : new string('x',160)),
                        "Missing clipped title or selected wrong window");
                    if (before) change("longB");
                    int checks=0;
                    string outcome="selected";
                    try
                    {
                        app.SelectAppWindow((string)item["window_id"],()=>{
                            checks++;
                            if (!before) change(action=="short" ? "short" : "longB");
                            return true;
                        });
                    }
                    catch(LiveFailure ex) { outcome=ex.Code; }
                    var listed=app.AppWindows();
                    var original=listed.Single(r=>Equals(r["title"],"Guard main"));
                    bool same=Equals(original["selected"],true);
                    bool ok=outcome=="window_id" && checks==(before ? 0 : 1) && same &&
                        Equals(listed.Single(r=>r!=original)["title"],action=="short" ? "Card B" : new string('x',160));
                    if (!ok) failures++;
                    Console.WriteLine("{0} native title {1}, confirms={2}, outcome={3}, kept original={4}",
                        ok ? "PASS":"FAIL",action,checks,outcome,same);
                    if (!same) app.SelectAppWindow((string)original["window_id"]);
                }
                var card=app.AppWindows().Single(r=>Equals(r["selected"],false));
                app.SelectAppWindow((string)card["window_id"]);
                Check(((string)app.Inspect(0)["text"]).Contains("Part B"),"Stable long title did not select card B");
                Console.WriteLine("PASS stable long title selected, card B content verified");
                Check(failures==0,"Unexpected native guard outcomes "+failures);
            }
        }

        private static void OverviewGuards(string path,string home)
        {
            var options=OptionsFor(path,true);
            options.ManagedDrawing=true;
            ApplicationImage image;
            ApplicationChannel.CheckProgram(path,out image,true);
            options.ProgramDigest=image.Fingerprint;
            using(var app=new Workspace(options))
            using(var watch=new UsageSample.ForegroundCheck(app))
            {
                Check(app.IsAgent && app.DrawForms && SpinWait.SpinUntil(()=>app.AppWindows().Length==2,3000),
                    "Missing isolated overview guard windows");
                foreach(string test in new[]{"longA","switch","longB"})
                {
                    GuardSignal(home,test=="longB" ? "longB" : "longA");
                    int card=Array.FindIndex(app.AppWindows(),w=>Equals(w["selected"],false));
                    int checks=0;
                    var overview=app.Overview("tiles",0,()=>{
                        if (++checks==card+1 && test=="switch") GuardSignal(home,"longB");
                        return true;
                    });
                    Check(card>=0 && checks==2 && overview.Windows.Length==2 &&
                        Equals(overview.Windows[card]["title"],new string('x',160)) &&
                        Equals(overview.Windows[1-card]["selected"],true) &&
                        Equals(overview.Regions[1-card]["captured"],true),"Unexpected overview order");
                    var box=overview.Regions[card];
                    bool a=false,b=false;
                    using(var stream=new MemoryStream(overview.Picture.Png))
                    using(var bmp=new Bitmap(stream))
                    {
                        int left=(int)box["x"],top=(int)box["y"];
                        for(int y=top+36;y<top+(int)box["height"];y+=4)
                        for(int x=left;x<left+(int)box["width"];x+=4)
                        {
                            int color=bmp.GetPixel(x,y).ToArgb()&0xffffff;
                            a|=color==0x105c7f;
                            b|=color==0xb3741d;
                        }
                    }
                    Check(Equals(box["captured"],test!="switch") && a==(test=="longA") && b==(test=="longB"),
                        "Clipped title mislabelled card "+test);
                    if (test=="switch")
                    {
                        GuardSignal(home,"longA");
                        Fails(()=>app.SelectAppWindow((string)overview.Windows[card]["window_id"]),"window_id");
                    }
                    Console.WriteLine("PASS overview {0} captured={1} marker A={2} B={3}",test,box["captured"],a,b);
                }
            }
        }

        private static byte[] InputPixels(Frame frame)
        {
            using (var stream=new MemoryStream(frame.Png))
            using (var image=new Bitmap(stream)) return AgentProtocol.PixelDigest(image);
        }

        private static void CrossGuards(string path,string home)
        {
            File.WriteAllText(Path.Combine(home,"cross-guards.flag"),"");
            var options=OptionsFor(path,true);
            options.ManagedDrawing=true;
            ApplicationImage image;
            ApplicationChannel.CheckProgram(path,out image,true);
            options.ProgramDigest=image.Fingerprint;
            using(var app=new Workspace(options))
            using(var watch=new UsageSample.ForegroundCheck(app))
            {
                Check(app.IsAgent && app.DrawForms,"Expected isolated managed fixture");
                Func<string,string> change=action=>{
                    string file=Path.Combine(home,"cross-"+action);
                    File.WriteAllText(file+".request","");
                    string state=ReceiveAck(file+".ack",action);
                    Check(action=="status" || action=="twins" || state=="ok","Invalid cross change "+action+" "+state);
                    return state;
                };
                const string zero="0 0 0 0 0";
                const string twins=zero+" / "+zero;
                foreach(string swap in new[]{"src","dst","title"})
                foreach(string gesture in swap=="src" ? new[]{"drag_across","drag","click"} : new[]{"drag_across"})
                {
                    change("reset");
                    var frame=app.Capture(true);
                    var p=InputOrigin(frame);
                    int x=p.X+80,y=p.Y+160;
                    int u=gesture=="drag_across" ? p.X+480 : gesture=="drag" ? x+50 : x;
                    change(swap);
                    Check(InputPixels(frame).SequenceEqual(InputPixels(app.Capture())),
                        "Identical panel pixels not established");
                    int checks=0;
                    Fails(()=>app.Pointer(frame.Ticket,gesture,x,y,u,y,()=>{checks++;return true;}),"frame_target");
                    Fails(()=>app.Pointer(frame.Ticket,gesture,x,y,u,y),"frame_changed");
                    Check(checks==0 && change("status")==zero+" / "+twins && change("twins")==twins,
                        "Replacement received a message before rejection");
                    Console.WriteLine("PASS equal pixels, {0} swapped before {1}, all five panel counters zero",swap,gesture);
                }
                change("reset");
                var prior=app.Capture(true);
                Fails(()=>app.ReadFrame(true,false,()=>{change("src");return true;}),"frame_target");
                Fails(()=>app.Pointer(prior.Ticket,"drag_across",80,160,480,160),"frame_changed");
                Check(change("status")==zero+" / "+twins && change("twins")==twins,
                    "Route changed during capture without invalidating its ticket");
                Console.WriteLine("PASS source changed inside rendering callback, action frame refused and prior ticket consumed");
                int failures=0;
                // x=233 and x=473 are between two moves, x=330 is on the
                // fifth move. At x=260, y=160..167 has ideal y=163.15 but
                // the rounded move segment runs at 162.6 through a field
                // ending at 163. Change only after passing preflight.
                foreach(var item in new[]{
                    new {action="mask",at=1},new {action="mask",at=4},new {action="tail",at=9},
                    new {action="src",at=2},new {action="dst",at=2},
                    new {action="slope",at=1},new {action="cover",at=1},new {action="cover",at=2},
                    new {action="none",at=0}})
                {
                    change("reset");
                    var frame=app.Capture(true);
                    var p=InputOrigin(frame);
                    int x=p.X+80,y=p.Y+160,u=p.X+480;
                    int v=item.action=="slope" ? y+7 : y;
                    int checks=0;
                    string result="delivered";
                    try
                    {
                        app.Pointer(frame.Ticket,"drag_across",x,y,u,v,()=>{
                            if (++checks==CrossPictureChecks+item.at && item.at!=0) change(item.action);
                            return true;
                        });
                    }
                    catch(LiveFailure ex) { result=ex.Code; }
                    string state=change("status");
                    int moves=item.at==0 ? 8 : Math.Max(0,item.at-2);
                    int releaseX=item.at==0 ? 460 : 60+50*Math.Min(4,moves);
                    string source=item.at==1 ? zero : "1 "+moves+" 1 "+releaseX+" 35";
                    string expected=item.at==0 ? "delivered" : item.at>1 ? "partial" :
                        item.action=="cover" ? "frame_target" : "point";
                    Fails(()=>app.Pointer(frame.Ticket,"drag_across",x,y,u,v),"frame_changed");
                    bool stable=change("status")==state && change("twins")==twins;
                    bool ok=stable && checks==CrossPictureChecks+(item.at==0 ? 10 : item.at) && result==expected &&
                        state==source+" / 0 0 0 0 0 / 0 0 0 0 0";
                    if (!ok) failures++;
                    Console.WriteLine("{0} cross {1}@{2}, confirms={3}, outcome={4}, down/move/up/x/y source, destination, cover={5}, replay stable={6}",
                        ok ? "PASS" : "FAIL",item.action,item.at,checks,result,state,stable);
                }
                Check(failures==0,"Unexpected cross guard outcomes "+failures);
            }
        }

        internal static int Input()
        {
            Check(!Operation.Valid("capture_app_overview",new Map{{"workspace_id","test"},{"layout","desktop"},{"offset",1}}),
                "Paged desktop not rejected");
            Check(!Operation.ValidGesture("drag_across",true) && Operation.ValidGesture("drag_across",false),"Across gesture shape");
            Check(!Operation.ValidAppKey("ctrl+s","") && !Operation.ValidAppKey("ctrl+v","") &&
                NativeSurface.MenuShortcut("Paste\tCtrl+V")=="" && NativeSurface.MenuShortcut("Save as\tCtrl+Shift+S")=="ctrl+shift+s",
                "Menu commands cannot use keyboard permission");
            var account=AgentIdentity.Load();
            using(var folder=new AgentFolder(account.Sid,Guid.NewGuid(),Guid.NewGuid(),true))
            {
                string path=Path.Combine(folder.Root,"FixtureInput.exe");
                CopyFixture(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"FixtureInput.exe"),path);
                InputCase(path,true);
                InputCase(path,false);
                NativeGuards(path,folder.Home);
                OverviewGuards(path,folder.Home);
                CrossGuards(path,folder.Home);
            }
            return 0;
        }
    }
}
