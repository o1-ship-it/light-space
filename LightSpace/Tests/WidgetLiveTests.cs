using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal static partial class ApplicationTests
    {
        private static Point ColorCentre(Frame frame,int rgb)
        {
            int left=frame.Width,right=0,top=frame.Height,bottom=0,n=0;
            using (var stream=new MemoryStream(frame.Png))
            using (var bmp=new Bitmap(stream))
                for (int y=0;y<frame.Height;y+=2) for (int x=0;x<frame.Width;x+=2)
                    if ((bmp.GetPixel(x,y).ToArgb()&0xffffff)==rgb)
                    {
                        n++;
                        left=Math.Min(left,x); top=Math.Min(top,y);
                        right=Math.Max(right,x); bottom=Math.Max(bottom,y);
                    }
            Check(n>=200,"Missing independent target marker");
            return new Point((left+right)/2,(top+bottom)/2);
        }

        // Use separate receiver counters: rejecting the reply after a target
        // change is not enough if an unintended recipient already got it.
        private static void WidgetIdentity(Workspace w,Action<string> change,Func<string,long> count,
            Func<string> command,Func<string> button)
        {
            int failures=0;
            Action<bool,string> expect=(ok,why)=>{
                if (!ok) failures++;
                Console.WriteLine((ok?"PASS ":"FAIL ")+why);
            };
            Func<Action,string> outcome=action=>{
                try { action(); return "sent"; }
                catch (LiveFailure ex) { return ex.Code; }
            };
            int rounds=0;
            long prior=count("save");
            string result=outcome(()=>w.InvokeMenu(command(),()=>{ if (++rounds==3) change("stack"); return true; }));
            expect(rounds==3 && result=="menu" && count("save")==prior,
                "stacked page changed at last check result="+result+" effects="+(count("save")-prior));
            change("original");
            foreach(int when in new[]{0,3,5})
            {
                rounds=0;
                string ticket=button();
                long taps=count("tap")+count("replacement");
                if(when==0) change("swapButton");
                result=outcome(()=>w.Act(ticket,"press","",()=>{ if (++rounds==when) change("swapButton"); return true; }));
                Thread.Sleep(90);
                long delivered=count("tap")+count("replacement")-taps;
                expect((result=="press_target" || result=="stale") && delivered==0 && rounds>=when,
                    "toggle replacement at "+when+" confirmations="+rounds+" result="+result+" effects="+delivered);
            }
            prior=count("replacement");
            w.Act(button(),"press","");
            expect(count("replacement")==prior+1,"new button identity with a fresh inspection");
            var ticketed=w.Capture(true);
            Point point=ColorCentre(ticketed,0x2c74bc);
            change("raise");
            bool same=ticketed.Png.SequenceEqual(w.Capture().Png);
            result=outcome(()=>w.Pointer(ticketed.Ticket,"click",point.X,point.Y,point.X,point.Y));
            Thread.Sleep(100);
            expect(same && result=="frame_target" && count("layer-front")==0 && count("layer-back")==0,
                "same pixels="+same+" after raising sibling, result="+result+" front/back="+count("layer-front")+"/"+count("layer-back"));
            long visible=count("layer-front"),covered=count("layer-back");
            change("lower");
            var stable=w.Capture(true);
            w.Pointer(stable.Ticket,"click",point.X,point.Y,point.X,point.Y);
            Thread.Sleep(100);
            expect(count("layer-front")==visible+1 && count("layer-back")==covered,"unchanged stack delivers once to front");
            long clicks=count("replacement");
            change("behind");
            stable=w.Capture(true);
            result=outcome(()=>w.Pointer(stable.Ticket,"click",point.X,point.Y,point.X,point.Y));
            Thread.Sleep(120);
            expect(result=="sent" && count("layer-front")==visible+2 && count("stray")==0,
                "lower same-process top-level window does not cover a point, result="+result);
            result=outcome(()=>w.Act(button(),"press",""));
            expect(result=="sent" && count("replacement")==clicks+1 && count("stray")==0,
                "semantic click with another Qt window behind, result="+result);
            long shown=count("layer-front");
            clicks=count("replacement");
            stable=w.Capture(true);
            rounds=0;
            result=outcome(()=>w.Pointer(stable.Ticket,"click",point.X,point.Y,point.X,point.Y,()=>{
                if (++rounds==4) change("inFront");
                return true;
            }));
            Thread.Sleep(100);
            expect(rounds==4 && result=="point" && count("layer-front")==shown && count("stray")==0,
                "higher window at final confirmation denies pointer, rounds="+rounds+" result="+result);
            result=outcome(()=>w.Act(button(),"press",""));
            expect(result=="press_target" && count("replacement")==clicks && count("stray")==0,
                "covered press denied, result="+result);
            change("behind");
            rounds=0;
            result=outcome(()=>w.Act(button(),"press","",()=>{
                if (++rounds==5) change("inFront");
                return true;
            }));
            expect(rounds==5 && result=="press_target" && count("replacement")==clicks && count("stray")==0,
                "higher window during final semantic confirmation refused, rounds="+rounds+" result="+result);
            change("noOverlap");
            foreach(int when in new[]{0,5})
            {
                change("defaultA");
                string target=button();
                rounds=0;
                if (when==0) change("defaultB");
                result=outcome(()=>w.Act(target,"press","",()=>{
                    if (++rounds==when) change("defaultB");
                    return true;
                }));
                Thread.Sleep(100);
                expect((result=="press_target" || result=="stale") && rounds>=when &&
                    count("actionA")==0 && count("actionB")==0,
                    "default QAction changed at "+when+" rounds="+rounds+" result="+result+" effects="+count("actionB"));
            }
            prior=count("actionA");
            change("defaultA");
            w.Act(button(),"press","");
            expect(count("actionA")==prior+1,"new inspection bound to correct QAction");
            stable=w.Capture(true);
            result=outcome(()=>w.Pointer(stable.Ticket,"drag_across",point.X,point.Y,point.X+20,point.Y));
            expect(result=="unsupported" && count("layer-front")==shown && count("stray")==0,
                "no cross-control shortcut past Qt hit proof, result="+result);
            foreach(string mode in new[]{"otherObject","proxy","transform","full"})
            {
                change("objects");
                var shot=w.Capture(true,mode!="full");
                var p=ColorCentre(shot,0x2b76cf);
                long before=count("view-down");
                rounds=0;
                result=outcome(()=>w.Pointer(shot.Ticket,"click",p.X,p.Y,p.X,p.Y,()=>{
                    if (++rounds==2) change(mode=="full" ? "otherObject" : mode);
                    return true;
                }));
                Thread.Sleep(80);
                expect((result=="frame_target" || result=="frame_pixels") && rounds>=1 && count("view-down")==before,
                    "same-scene "+mode+" checks="+rounds+" result="+result+" delivered="+(count("view-down")-before)+
                    " front/spare="+count("front")+"/"+count("spare"));
            }
            change("objects");
            var valid=w.Capture(true,true);
            point=ColorCentre(valid,0x2b76cf);
            long original=count("front"), spare=count("spare"),released=count("front-up");
            w.Pointer(valid.Ticket,"click",point.X,point.Y,point.X,point.Y);
            Thread.Sleep(100);
            expect(count("front")==original+1 && count("spare")==spare && count("front-up")==released+1,
                "stable scene item delivered once, one up");
            change("changeOnDown");
            var drag=w.Capture(true,true);
            long up=count("view-up"),beforeMoves=count("view-move"),spareUp=count("spare-up");
            result=outcome(()=>w.Pointer(drag.Ticket,"drag",point.X,point.Y,point.X+20,point.Y+16));
            Thread.Sleep(100);
            expect(result=="partial" && count("front")==original+2 && count("view-move")==beforeMoves &&
                count("view-up")==up+1 && count("spare")==spare && count("spare-up")==spareUp,
                "same-scene replacement after down result="+result+" moves="+(count("view-move")-beforeMoves)+
                " up="+(count("view-up")-up)+" replacement releases="+(count("spare-up")-spareUp));
            foreach (string mode in new[]{"manualMove","manualSwap","manualJump","manualProxy","manualReuse","manualDownReuse"})
            {
                change(mode);
                var picture=w.Capture(true,true);
                var p=ColorCentre(picture,0x2b76cf);
                long n=count("view-move"),u=count("view-up"),d=count("view-down"),end=count("arrived");
                result=outcome(()=>w.Pointer(picture.Ticket,"drag",p.X,p.Y,p.X+102,p.Y+56));
                Thread.Sleep(100);
                bool ok=mode=="manualMove";
                expect(result==(ok?"sent":"partial") && count("view-move")==n+(ok?8:mode=="manualDownReuse"?0:1) &&
                    count("reusedArrived")==0 &&
                    count("view-down")==d+1 && count("view-up")==u+1 && count("arrived")==end+(ok?1:0),
                    mode+" result="+result+" moves="+(count("view-move")-n)+" up="+(count("view-up")-u)+
                    " reached="+(count("arrived")-end)+" incorrect arrivals="+count("reusedArrived"));
            }
            Check(failures==0,"Unexpected Qt identity outcomes "+failures);
        }

        // Both signals and counters are private disposable QA files. No
        // simulation of physical input or use of an existing user application.
        internal static int WidgetLive()
        {
            string qt=Environment.GetEnvironmentVariable("LIGHTSPACE_TEST_QT5_ROOT");
            using (var tree=new AgentFolder(AgentIdentity.Load().Sid,Guid.NewGuid(),Guid.NewGuid(),true))
            {
                const string exe="FixtureWidget.exe";
                var path=Path.Combine(tree.Root,exe);
                CopyFixture(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,exe),path);
                foreach (string part in new[]{"Core","Gui","Widgets"})
                {
                    string dll="Qt5"+part+".dll";
                    CopyFixture(Path.Combine(qt,"bin",dll),Path.Combine(tree.Root,dll));
                }
                var plugins=Directory.CreateDirectory(Path.Combine(tree.Root,"platforms"));
                CopyFixture(Path.Combine(qt,"plugins","platforms","qwindows.dll"),Path.Combine(plugins.FullName,"qwindows.dll"));
                Func<string,long> count=name=>{
                    var f=new FileInfo(Path.Combine(tree.Home,name));
                    return f.Exists ? f.Length : 0;
                };
                Action<string> change=mode=>{
                    long n=count("ack");
                    string file=Path.Combine(tree.Home,"request");
                    File.WriteAllText(file+".new",mode);
                    File.Move(file+".new",file);
                    Check(SpinWait.SpinUntil(()=>count("ack")==n+1,1500),"Missing test response "+mode);
                };
                ApplicationImage image;
                ApplicationChannel.CheckProgram(path,out image,true);
                Check(image.Widgets==5,"Qt 5 plugin missing");
                var settings=OptionsFor(path,true);
                settings.ProgramDigest=image.Fingerprint;
                settings.FrameworkMessages=true;
                settings.Widgets=5;
                using (var w=new Workspace(settings))
                using (var watch=new UsageSample.ForegroundCheck(w))
                {
                    Check(!Wire.Encode(w.Inspect(0)).Contains("PRIVATE-SYNTHETIC"),"Leaked masked fixture field");
                    Func<string,Map> tab=name=>((object[])w.Inspect(0)["controls"]).Cast<Map>().Single(
                        row=>Equals(row["role"],"tab") && Equals(row["name"],name));
                    int boundary=0;
                    var tabId=(string)tab("Second")["control_id"];
                    Fails(()=>w.Act(tabId,"invoke","",()=>++boundary<3),"expired");
                    Check(boundary==3 && count("page-changed")==0,"Denied tab switch committed");
                    tabId=(string)tab("Second")["control_id"];
                    boundary=0;
                    Fails(()=>w.Act(tabId,"invoke","",()=>{ if (++boundary==3) change("replacePage"); return true; }),"stale");
                    Check(boundary==3 && count("page-changed")==0,"Replaced tab selected");
                    tabId=(string)tab("Second")["control_id"];
                    change("duplicateTab");
                    Fails(()=>w.Act(tabId,"invoke",""),"stale");
                    Check(!((object[])w.Inspect(0)["controls"]).Cast<Map>().Any(row=>Equals(row["role"],"tab") &&
                        !Equals(row["name"],"First")) && count("page-changed")==0,"Ambiguous page offered");
                    change("removeTab");
                    tabId=(string)tab("Second")["control_id"];
                    boundary=0;
                    Fails(()=>w.Act(tabId,"invoke","",()=>{ if (++boundary==3) change("newRecord"); return true; }),"stale");
                    Check(boundary==3 && count("page-changed")==0,"Reused tab identity changed during approval");
                    Console.WriteLine("PASS duplicated tab name rejected, changed document hint invalidates a tab");
                    tabId=(string)tab("Second")["control_id"];
                    w.Act(tabId,"invoke","");
                    Fails(()=>w.Act(tabId,"invoke",""),"stale");
                    Check(count("page-changed")==1 && Equals(tab("Second")["value"],"已选中"),"Wrong Qt page");
                    w.Act((string)tab("First")["control_id"],"invoke","");
                    Check(Equals(tab("First")["value"],"已选中"),"Tab was not restored");
                    Console.WriteLine("PASS Qt tabs: last approval withdrawn, same-label page swapped, replay denied, selected state verified");
                    Func<string> command=()=>{
                        var commands=w.MenuCommands();
                        Check(!commands.Any(r=>((string)r["label"]).Contains("Twins") ||
                            ((string)r["label"]).Contains("Other owner")) &&
                            commands.Count(r=>((string)r["label"]).EndsWith("Salt & Pepper"))==1,"Menu ambiguity");
                        return (string)commands.Single(r=>((string)r["label"]).EndsWith("Save") &&
                            Equals(r["shortcut"],"ctrl+s"))["command_id"];
                    };
                    int checks=0;
                    string id=command();
                    Fails(()=>w.InvokeMenu(id,()=>++checks<3),"expired");
                    Thread.Sleep(120);
                    Check(checks==3 && count("save")==0,"Dispatched after last grant was denied");
                    Console.WriteLine("PASS final Qt menu denial after ready, 3 confirmations, zero effects");
                    checks=0;
                    Fails(()=>w.InvokeMenu(command(),()=>{ if (++checks==3) change("tab"); return true; }),"menu");
                    Check(checks==3 && count("save")==0,"Wrong document after approval");
                    change("reset");
                    change("focusLeft");
                    checks=0;
                    Fails(()=>w.InvokeMenu(command(),()=>{ if (++checks==3) change("focusRight"); return true; }),"menu");
                    Check(checks==3 && count("save")==0,"Saved a different active editor");
                    Console.WriteLine("PASS last confirmation switched active child, no menu effect");
                    id=command();
                    w.InvokeMenu(id);
                    Fails(()=>w.InvokeMenu(id),"menu");
                    Check(count("save")==1,"Expected exactly one menu effect");
                    Console.WriteLine("PASS ambiguity, shared action, tab switch, duplicate dispatch");
                    Func<string> button=()=>(string)((object[])w.Inspect(0)["controls"]).Cast<Map>().Single(row=>
                        Equals(row["name"],"Fixture toggle") && Equals(Wire.Field(row,"press_candidate"),true))["control_id"];
                    checks=0;
                    try { Fails(()=>w.Act(button(),"press","",()=>++checks<5),"expired"); }
                    finally { Console.WriteLine("Widget press veto, rounds="+checks+" effects="+count("tap")); }
                    Check(checks==5 && count("tap")==0,"Press after final denial");
                    checks=0;
                    Fails(()=>w.Act(button(),"press","",()=>{ if (++checks==5) change("cover"); return true; }),"press_target");
                    Check(checks==5 && count("tap")==0,"Sent through a last-minute overlay");
                    change("reset");
                    w.Act(button(),"press","");
                    Check(count("tap")==1,"Unexpected number of toggle events");
                    Console.WriteLine("PASS Qt button, fifth-round denial, final overlay, one valid click");
                    Func<Map> input=()=>{
                        var fields=w.KeyTargets();
                        Check(fields.Length==1 && !Wire.Encode(new Map {{"fields",fields}}).Contains("PRIVATE-SYNTHETIC"),
                            "Unsafe Qt edit list");
                        var field=fields[0];
                        Check(Equals(field["name"],"Document") && !field.ContainsKey("ticket"),"Wrong edit identity");
                        return field;
                    };
                    string keyId=(string)input()["target_id"];
                    checks=0;
                    Fails(()=>w.AppKey(keyId,"insert_text","Incorrect",()=>++checks<3),"expired");
                    Check(checks==3 && Equals(input()["preview"],"Draft"),"Revoked edit took effect");
                    keyId=(string)input()["target_id"];
                    checks=0;
                    Fails(()=>w.AppKey(keyId,"ctrl+a","",()=>{ if(++checks==3) change("tab"); return true; }),"key_target");
                    Check(checks==3,"Missing edit approval");
                    change("reset");
                    keyId=(string)input()["target_id"];
                    Check(w.AppKey(keyId,"ctrl+a",""),"Select all");
                    Fails(()=>w.AppKey(keyId,"ctrl+a",""),"key_target");
                    var selected=input();
                    Check(Equals(selected["selection_start"],0) && Equals(selected["selection_end"],5),"Selection bounds");
                    const string text="轻境文件 🧪";
                    Check(w.AppKey((string)selected["target_id"],"insert_text",text),"Edit failed");
                    var completed=input();
                    Check(Equals(completed["preview"],text) && Equals(completed["length"],text.Length) &&
                        Equals(completed["selection_start"],text.Length) && Equals(completed["selection_end"],text.Length),
                        "Incorrect text or UTF-16 selection");
                    Fails(()=>w.AppKey((string)completed["target_id"],"insert_text","a\nb"),"key");
                    Console.WriteLine("PASS Qt scoped edit, Unicode, selection, masked fields, denial, tab change, replay");
                    change("overlay");
                    Func<Frame,int,bool> contains=(f,color)=>{
                        using (var ms=new MemoryStream(f.Png))
                        using (var bmp=new Bitmap(ms))
                            for (int y=0;y<bmp.Height;y+=3) for (int x=0;x<bmp.Width;x+=3)
                                if ((bmp.GetPixel(x,y).ToArgb()&0xffffff)==color) return true;
                        return false;
                    };
                    var full=w.Capture();
                    var crop=w.Capture(false,true);
                    Check(contains(full,0xa83fcd) && !contains(crop,0xa83fcd) && contains(crop,0x147d70) && contains(crop,0xb15f1e),
                        "Overlay included in the scene or marker missing");
                    change("reset");
                    change("mask");
                    Fails(()=>w.Capture(false,true),"qt_canvas");
                    change("reset");
                    Console.WriteLine("PASS direct viewport excludes off-center overlay, masked ancestor rejected");
                    var active=w.Capture(true,true);
                    int left=active.Width/3,top=active.Height/3;
                    change("watchPaint");
                    foreach (int deny in new[]{1,3,4})
                    {
                        active=w.Capture(true,true);
                        long paints=count("view-paint");
                        checks=0;
                        Fails(()=>w.Pointer(active.Ticket,"click",left,top,left,top,()=>++checks<deny),"expired");
                        long observed=count("view-paint")-paints;
                        Check(checks==deny && observed==(deny==1?0:deny==3?1:2) && count("press")==0,
                            "Comparison after revocation or early input: checks="+checks+" paints="+observed);
                        Console.WriteLine("PASS Qt comparison veto at {0}, paints {1}, no presses",deny,observed);
                    }
                    change("endPaint");
                    active=w.Capture(true,true);
                    checks=0;
                    bool refused=false;
                    try { w.Pointer(active.Ticket,"click",left,top,left,top,()=>{
                        if (++checks==2) change("scene");
                        return true;
                    }); }
                    catch (LiveFailure ex) { if (ex.Code!="frame_target") throw; refused=true; }
                    Console.WriteLine("Scene swap during grant, checks="+checks+" refused="+refused+" presses="+count("press"));
                    Check(refused && checks>=1 && count("press")==0,"Wrong scene received input");
                    change("afterPress");
                    active=w.Capture(true,true);
                    Fails(()=>w.Pointer(active.Ticket,"drag",left,top,left+70,top+33),"partial");
                    Action<long> settle=n=>{
                        // Windows can acknowledge a message before Qt handles
                        // its translated event. Wait for the fixture's evidence.
                        SpinWait.SpinUntil(()=>count("up")>=n,900);
                        Thread.Sleep(55);
                        Console.WriteLine("Observed down/move/up/double = "+count("press")+"/"+count("move")+"/"+count("up")+"/"+count("double"));
                    };
                    settle(1);
                    Check(count("press")==1 && count("move")==0 && count("up")==1,
                        "Drag continued into new scene or original button not released");
                    Console.WriteLine("PASS scene replaced on down, no moves, one release, partial status");
                    change("afterPress");
                    active=w.Capture(true,true);
                    try
                    {
                        w.Pointer(active.Ticket,"double_click",left,top,left,top);
                        throw new InvalidOperationException("Second click after scene replacement. Down="+
                            count("press")+" double="+count("double")+" up="+count("up"));
                    }
                    catch (LiveFailure failure)
                    {
                        if (failure.Code=="partial") settle(2);
                        if (failure.Code=="partial")
                            Check(count("press")==2 && count("up")==2,"Expected single press on double");
                        else if (failure.Code=="unsupported")
                            Check(count("press")==1 && count("up")==1,"Unsupported double click sent input");
                        else throw;
                        Console.WriteLine("Double-click transition "+failure.Code);
                    }
                    Check(count("double")==0,"Second target received double click");
                    change("reset");
                    long down=count("press");
                    active=w.Capture(true,true);
                    w.Pointer(active.Ticket,"drag",left,top,left+70,top+33);
                    settle(down+1);
                    Check(count("press")==down+1 && count("move")==8 && count("up")==down+1,
                        "Safe drag not delivered once");
                    Console.WriteLine("PASS stable drag, eight moves, one release");
                    var fullAction=w.Capture(true);
                    int mx=0,my=0;
                    using (var stream=new MemoryStream(fullAction.Png))
                    using (var bitmap=new Bitmap(stream))
                        for (int y=0;y<bitmap.Height;y++) for (int x=0;x<bitmap.Width;x++)
                            if ((bitmap.GetPixel(x,y).ToArgb()&0xffffff)==0x147d70) {mx=x;my=y;}
                    Check(mx>0 && my>0,"Missing full-window hit marker");
                    checks=0;
                    Fails(()=>w.Pointer(fullAction.Ticket,"click",mx,my,mx,my,()=>{
                        if (++checks==2) change("scene"); return true;
                    }),"frame_target");
                    Check(checks==2 && count("press")==down+1,"Full-window swapped target");
                    Console.WriteLine("PASS full-frame scene swap refused, no extra presses");
                    down=count("press");
                    for (int i=0;i<2;i++)
                    {
                        active=w.Capture(true,true);
                        w.Pointer(active.Ticket,"click",left,top,left,top);
                    }
                    settle(down+2);
                    Console.WriteLine("Qt event times, wall-clock / event clock in ms");
                    Console.WriteLine(File.ReadAllText(Path.Combine(tree.Home,"timeline")));
                    Check(count("press")==down+2 && count("up")==down+2 && count("double")==0,
                        "Independent rapid clicks were merged");
                    Console.WriteLine("PASS two consecutive approved clicks, two presses, zero double clicks");
                    string dialog=(string)w.MenuCommands().Single(r=>((string)r["label"]).EndsWith("Test dialog"))["command_id"];
                    w.InvokeMenu(dialog);
                    Check(SpinWait.SpinUntil(()=>w.AppWindows().Any(r=>Equals(r["title"],"Fixture modal")),3200),
                        "No modal window");
                    w.SelectAppWindow((string)w.AppWindows().Single(r=>Equals(r["title"],"Fixture modal"))["window_id"]);
                    Frame dialogFrame=w.Capture();
                    Check(dialogFrame.Width>=360 && dialogFrame.Height>=170,"Missing modal frame");
                    Func<string> edit=()=>(string)w.KeyTargets().Single(r=>Equals(r["preview"],"Modal draft"))["target_id"];
                    Check(w.AppKey(edit(),"ctrl+a","") && w.AppKey(edit(),"insert_text","Modal result"),"Modal field not edited");
                    Press(w,"Confirm fixture");
                    Check(SpinWait.SpinUntil(()=>count("modal")==1,2100),"Wrong modal effect");
                    w.SelectAppWindow((string)w.AppWindows().Single(r=>Equals(r["title"],"LightSpace Synthetic"))["window_id"]);
                    Check(w.Capture().Width==full.Width,"Parent not available after modal dialog");
                    Console.WriteLine("PASS nested modal loop, private frame, authorized text, one confirmed result");
                    WidgetIdentity(w,change,count,command,button);
                }
                File.WriteAllText(path+".skip","");
                Fails(()=>{ using (var ignored=new Workspace(settings)) {} },"qt_connect");
                Check(!ApplicationChannel.Running(path),"Unresponsive extension left an unapproved process");
                Console.WriteLine("PASS compatible files without active extension refused, process exited");
            }
            return 0;
        }
    }
}
