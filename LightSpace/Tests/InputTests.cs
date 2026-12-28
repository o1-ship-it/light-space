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
                    frame=t.Capture(true);
                    int decisions=0;
                    Fails(()=>t.Pointer(frame.Ticket,"drag_across",x,y,u,y,()=>++decisions<4),"partial");
                    string stopped=(string)t.Inspect(0)["text"];
                    Check(decisions==4 && stopped.Contains("中止 2 160 35"),"Drag did not end at last allowed point "+decisions+" "+stopped);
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
            }
            return 0;
        }
    }
}