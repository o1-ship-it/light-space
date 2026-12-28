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
        private static void Check(bool value, string reason)
        {
            if (!value) throw new InvalidOperationException(reason);
        }

        private static Options OptionsFor(string target, bool canvas = false)
        {
            return new Options { Kind = SpaceKind.Application, Program = target, UseAgent = true, AllowCanvas = canvas };
        }

        private static string Control(Map page, string name)
        {
            var items = ((object[])page["controls"]).Cast<Map>().ToArray();
            var match = items.SingleOrDefault(x => name == null ? (string)x["action"] == "set_text" : (string)x["name"] == name);
            if (match == null) throw new Exception("Missing fixture control: " + name + " from " + String.Join("/",items.Select(x => x["name"])));
            return (string)match["control_id"];
        }

        private static void Press(Workspace t, string label)
        {
            t.Act(Control(t.Inspect(0),label), "invoke", "");
        }

        private static void Rename(Workspace t)
        {
            t.Act(Control(t.Inspect(0),null),"set_text","轻境联调");
            Press(t,"确认名称");
            Check(((string)t.Inspect(0)["text"]).Contains("已确认 · 轻境联调"),"Value not updated");
        }

        private static Point FindNode(Frame frame, bool moved)
        {
            int color = moved ? 0xc15c1d : 0x0d7562;
            using (var input = new MemoryStream(frame.Png))
            using (var image = new Bitmap(input))
            {
                int xMin = image.Width, yMin = image.Height, xMax = -1, yMax = -1;
                for (int y=140; y<440; y++)
                for (int x=70; x<350; x++)
                    if ((image.GetPixel(x,y).ToArgb() & 0xffffff)==color)
                    {
                        xMin=Math.Min(xMin,x); xMax=Math.Max(xMax,x);
                        yMin=Math.Min(yMin,y); yMax=Math.Max(yMax,y);
                    }
                Check(xMax-xMin>=58 && xMax-xMin<=64 && yMax-yMin>=58 && yMax-yMin<=64,"Missing or wrong node pixels");
                return new Point((xMin+xMax+1)/2,(yMin+yMax+1)/2);
            }
        }

        private static void Fails(Action test, string expected)
        {
            try { test(); }
            catch (LiveFailure ex) { if(ex.Code==expected) return; throw; }
            throw new Exception("Expected "+expected);
        }

        private static void GestureCheck(Workspace t)
        {
            var frame = t.Capture(true);
            Point a = FindNode(frame,false);
            int x=a.X,y=a.Y;
            Check(LiveCommon.IsId(frame.Ticket),"No gesture frame");
            t.Capture(true);
            Fails(()=>t.Pointer(frame.Ticket,"click",x,y,x,y),"frame_changed");
            frame=t.Capture(true);
            Fails(()=>t.Pointer(frame.Ticket,"click",frame.Width,1,frame.Width,1),"point");
            frame=t.Capture(true);
            Fails(()=>t.Pointer(frame.Ticket,"drag",x,y,x,y+203),"point");
            frame=t.Capture(true);
            int decisions=0;
            Fails(()=>t.Pointer(frame.Ticket,"click",x,y,x,y,()=>{ decisions++;return false; }),"expired");
            Check(decisions==1 && FindNode(t.Capture(),false)==a,"Revoked gesture reached window");
            frame=t.Capture(true);
            t.Pointer(frame.Ticket,"click",x,y,x,y);
            Fails(()=>t.Pointer(frame.Ticket,"click",x,y,x,y),"frame_changed");
            var drag=t.Capture(true);
            var selected=FindNode(drag,true);
            Check(Math.Abs(a.X-selected.X)<=1 && Math.Abs(a.Y-selected.Y)<=1,"Click missed");
            t.Pointer(drag.Ticket,"drag",selected.X,selected.Y,selected.X+107,selected.Y+30);
            var result=t.Capture(true);
            var moved=FindNode(result,true);
            var output=(string)t.Inspect(0)["text"];
            Console.WriteLine("Moved node to "+moved+" at "+output.Split('\n')[2]);
            Check(moved.X-selected.X==107 && moved.Y-selected.Y==30 && output.Contains("节点 A"),"Dragged to wrong point");
            File.WriteAllBytes(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,t.IsAgent?"MovedAgent.png":"MovedUser.png"),result.Png);
            Press(t,"重置位置");
            Fails(()=>t.Pointer(result.Ticket,"click",x,y,x,y),"frame_changed");
            Check(((string)t.Inspect(0)["text"]).Contains("等待移动节点"),"Reset did not complete");
            var reset=t.Capture();
            File.WriteAllBytes(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,t.IsAgent?"ResetAgent.png":"ResetUser.png"),reset.Png);
            Check(FindNode(reset,false)==a,"Failed reset");
            Console.WriteLine("PASS "+t.ExecutionIdentity+" click and drag on a custom client. Readback and pixels verified, replaced, cross-control and out-of-bounds denied.");
        }

        private static void CheckDialogs(bool agent)
        {
            var settings=OptionsFor(ApplicationChannel.Drawing,true);
            settings.UseAgent=agent;
            using (var t = new Workspace(settings))
            using (var watch = new UsageSample.ForegroundCheck(t))
            {
                Check(t.IsAgent==agent && t.ExecutionIdentity == (agent?"light_space_agent":"current_user"),"wrong identity");
                var f = t.Capture();
                File.WriteAllBytes(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,agent?"BoardAgent.png":"BoardUser.png"),f.Png);
                Check(f.Width > 800 && f.Height > 510,"drawing pixels");
                GestureCheck(t);
                Press(t,"打开详情 A");
                Press(t,"打开详情 B");
                Check(SpinWait.SpinUntil(()=>t.AppWindows().Length==3,5000),"No nested application window");
                var original = t.AppWindows();
                var details = original.Where(x=>Equals(x["title"],"轻境 · 详情")).ToArray();
                Check(details.Length==2 && details.Count(x=>Equals(x["primary_process"],true))==1 &&
                    details.Select(x=>x["number"]).Distinct().Count()==2,"Could not distinguish same-title windows");
                var ids = original.Select(x => (string)x["window_id"]).ToArray();
                Check(ids.Distinct().Count() == 3,"Duplicate window IDs");
                Fails(()=>t.SelectAppWindow((string)details[0]["window_id"],()=>false),"expired");
                Check(t.Capture().Width>800,"Revoked window switch took effect");
                t.AppWindows();
                bool stale = false;
                try { t.SelectAppWindow(ids[0]); } catch (LiveFailure e) { stale = e.Code=="window_id"; }
                Check(stale,"Old selection accepted");
                bool a = false, b = false;
                for(int i=0; i<2; i++)
                {
                    var list = t.AppWindows();
                    t.SelectAppWindow((string)list.First(x=>Equals(x["title"],"轻境 · 详情"))["window_id"]);
                    var text = (string)t.Inspect(0)["text"];
                    a |= text.Contains("本进程 · 卡片 A");
                    b |= text.Contains("子进程 · 卡片 B");
                    Check(t.Capture().Width<790,"Dialog capture wrong");
                    Rename(t);
                    Press(t,"关闭详情");
                    Check(SpinWait.SpinUntil(()=>t.AppWindows().Length == 2-i,3000),"Dialog did not close");
                    bool rejected = false;
                    try { t.Capture(); } catch(LiveFailure ex){ rejected = ex.Code=="choose_window"; }
                    Check(rejected && t.Valid, "Silent retarget or session loss");
                }
                Check(a && b,"Wrong process");
                t.SelectAppWindow((string)t.AppWindows().Single()["window_id"]);
                Check(t.Capture().Width>800,"Lost primary window");
                Console.WriteLine("PASS "+t.ExecutionIdentity+" GUI, two identical titles, child process, select/inspect/edit/verify, stale handle refused, main recovered");
            }
        }

        private static void Basic()
        {
            using (var w = new Workspace(OptionsFor(ApplicationChannel.Demo)))
            {
                Fails(()=>w.Capture(true),"scope");
                var f = w.Capture();
                var evidence = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"FormsAgent.png");
                File.WriteAllBytes(evidence,f.Png);
                Check(w.IsAgent && w.Valid && w.AppWindows().Length == 1,"Not an independent process");
                Fails(()=>w.Act(Control(w.Inspect(0),null),"set_text","撤回的操作",()=>false),"expired");
                Check(!Wire.Encode(w.Inspect(0)).Contains("撤回的操作"),"Revoked edit reached window");
                w.Act(Control(w.Inspect(0),null),"set_text","独立账户验证");
                Press(w,"生成预览");
                var text = (string)w.Inspect(0)["text"];
                Check(text.Contains("「独立账户验证」") && !f.Png.SequenceEqual(w.Capture().Png), "No text or pixel change");
                Console.WriteLine("PASS independent application: real WinForms value, button and new pixels");
            }
        }

        private static void ExternalProgram()
        {
            // This tree is disposable, generated by the test and read-only for
            // the agent. No real documents, installed course tools or ACL edits.
            var account = AgentIdentity.Load();
            using (var tree = new AgentFolder(account.Sid,Guid.NewGuid(),Guid.NewGuid(),true))
            {
                string wpf = Path.Combine(tree.Root,"FixtureWpf.exe");
                using (var source = File.OpenRead(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"FixtureWpf.exe")))
                using (var copy = new FileStream(wpf,FileMode.CreateNew,FileAccess.Write)) source.CopyTo(copy);
                foreach(bool agent in new[]{false,true})
                {
                    var settings = OptionsFor(wpf,true);
                    settings.ManagedDrawing = settings.UseAgent = agent;
                    using(var target=new Workspace(settings))
                    {
                        Map first=null;
                        Check(SpinWait.SpinUntil(delegate
                        {
                            first=target.Inspect(0);
                            return ((object[])first["controls"]).Length==3;
                        },6000),"WPF controls unavailable");
                        Check(!Wire.Encode(first).Contains("MOCK-HIDDEN") && !Wire.Encode(first).Contains("合成密码"),
                            "WPF password exposed");
                        Frame before=null;
                        if (agent)
                        {
                            before=target.Capture(true);
                            int x=before.Width/3, y=before.Height/4;
                            Fails(()=>target.Pointer(before.Ticket,"click",x,y,x,y),"point");
                            var secret=target.Capture(true);
                            y=before.Height*37/100;
                            Fails(()=>target.Pointer(secret.Ticket,"click",x,y,x,y),"point");
                        }
                        Fails(()=>target.Act(Control(target.Inspect(0),null),"set_text","撤回的操作",()=>false),"expired");
                        Check(!Wire.Encode(target.Inspect(0)).Contains("撤回的操作"),"Revoked WPF edit reached window");
                        target.Act(Control(target.Inspect(0),null),"set_text","软件测试课");
                        Press(target,"包含示例");
                        Check(SpinWait.SpinUntil(()=>((string)target.Inspect(0)["text"]).Contains("已选中"),4000),"WPF toggle");
                        Press(target,"写入结果");
                        Check(SpinWait.SpinUntil(()=>((string)target.Inspect(0)["text"]).Contains("含示例 · 软件测试课"),4000),
                            "WPF write did not take effect");
                        Console.WriteLine("PASS "+target.ExecutionIdentity+" WPF masked field excluded, set, toggle, invoke and readback");
                        try
                        {
                            var shot=target.Capture();
                            Check(shot.Width>400 && shot.Height>250 && (before==null || !before.Png.SequenceEqual(shot.Png)),
                                "No WPF drawing update");
                            File.WriteAllBytes(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Wpf"+agent+".png"),shot.Png);
                            Console.WriteLine("PASS "+target.ExecutionIdentity+" WPF drawing "+shot.Width+"x"+shot.Height);
                        }
                        catch(LiveFailure ex)
                        {
                            if (agent || ex.Code!="pixels" || target.LastFrame!=null) throw;
                            Console.WriteLine("OBSERVED WPF without managed drawing, no reliable pixels");
                        }
                    }
                }
                string path = Path.Combine(tree.Root,"FixtureControls.exe");
                using (var source = File.OpenRead(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"FixtureControls.exe")))
                using (var copy = new FileStream(path,FileMode.CreateNew,FileAccess.Write)) source.CopyTo(copy);
                ApplicationImage original;
                ApplicationChannel.CheckProgram(path,out original,true);
                var o=OptionsFor(path,true);
                o.ProgramDigest=original.Fingerprint;
                o.ManagedDrawing=true;
                using(var w=new Workspace(o))
                {
                    var report=w.Inspect(0);
                    Check(!Wire.Encode(report).Contains("MASKED-SYNTHETIC"),"Password text leaked");
                    Check(((object[])report["controls"]).Cast<Map>().Count(x=>Equals(x["action"],"set_text"))==1,"Password editable");
                    var f=w.Capture(true);
                    Fails(()=>w.Pointer(f.Ticket,"click",53,119,53,119),"point");
                    w.Act(Control(w.Inspect(0),null),"set_text","外部程序");
                    Press(w,"生成预览");
                    var changed=w.Capture();
                    using(var stream=new MemoryStream(changed.Png))
                    using(var image=new Bitmap(stream))
                        Check((image.GetPixel(615,335).ToArgb() & 0xffffff)==0xa04a24,"Incorrect managed pixels");
                    Check(w.IsAgent && w.DrawForms && !f.Png.SequenceEqual(changed.Png) &&
                        ((string)w.Inspect(0)["text"]).Contains("「外部程序」"), "Managed child mismatch");
                    File.WriteAllBytes(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ExternalAgent.png"),changed.Png);
                    Press(w,"延时刷新");
                    var pending=w.Capture(true);
                    Check(SpinWait.SpinUntil(()=>((string)w.Inspect(0)["text"]).Contains("已自动刷新"),5000),
                        "Delayed redraw did not occur");
                    Fails(()=>w.Pointer(pending.Ticket,"click",393,79,393,79),"frame_pixels");
                    Check(((string)w.Inspect(0)["text"]).Contains("已自动刷新"),"Stale click reached app");
                    Console.WriteLine("PASS same HWND and geometry, changed pixels prevented dispatch");
                    Press(w,"跳过绘制");
                    int revision=w.Revision;
                    var check=ApplicationCheck.Measure(w);
                    Check(check.Located && !check.CanTry && !check.Rendered && !check.MayTryPointer && w.LastFrame==null &&
                        w.Revision==revision,"Bad degraded compatibility report");
                    Fails(()=>w.Capture(),"pixels");
                    Check(w.LastFrame==null && w.Valid,"Returned stale managed pixels");
                    Console.WriteLine("PASS independent, unmodified standalone WinForms EXE, editable text, masked control rejected, exact pixels, blank frame rejected");
                }
                o.ManagedDrawing=false;
                using(var w=new Workspace(o))
                {
                    w.Act(Control(w.Inspect(0),null),"set_text","原生进程");
                    Press(w,"生成预览");
                    Check(((string)w.Inspect(0)["text"]).Contains("「原生进程」"),"Direct process interaction");
                    var listed=w.AppWindows().Single();
                    Press(w,"窗口更新");
                    Fails(()=>w.SelectAppWindow((string)listed["window_id"]),"window_id");
                    var result=ApplicationCheck.Measure(w);
                    Check(result.Located && result.Readable && result.CanTry && !result.Rendered &&
                        !result.MayTryPointer && w.LastFrame==null,"Controls without pixels not reported");
                    Console.WriteLine("PASS direct EXE, independent controls without pixels, capability report, changed title rejected");
                }
                // Only change the generated, disposable test copy.
                using (var changed=new FileStream(path,FileMode.Append,FileAccess.Write)) changed.WriteByte(0x55);
                foreach (bool agent in new[]{true,false})
                {
                    o.UseAgent=agent;
                    Fails(()=>{using(var unused=new Workspace(o)){}}, "image_changed");
                }
                Console.WriteLine("PASS both identities refused a replaced EXE before launch");
            }
        }

        internal static int CheckImage(string path)
        {
            ApplicationImage info = null;
            try
            {
                ApplicationChannel.CheckProgram(path,out info);
                Console.WriteLine(Path.GetFileName(path)+" | INSPECT ONLY | "+info.Description);
                return 0;
            }
            catch (LiveFailure ex)
            {
                Console.WriteLine(Path.GetFileName(path)+" | BLOCKED "+ex.Code+" | "+
                    (info==null ? "" : info.Description+" | ")+ex.Message);
                return 2;
            }
        }

        private static void CheckMetadata()
        {
            string root=AppDomain.CurrentDomain.BaseDirectory;
            string admin=Path.Combine(root,"FixtureAdmin.exe");
            string normal=Path.Combine(root,"FixtureControls.exe");
            Fails(()=>ApplicationChannel.CheckProgram(admin),"elevation");
            ApplicationImage profile;
            ApplicationChannel.CheckProgram(normal,out profile);
            Check(profile.Machine=="x64" && profile.Managed,"Missing .NET image metadata");
            Console.WriteLine("PASS metadata only, GUI x64 CLR identified, requireAdministrator blocked");
        }

        // Optional wall-clock test. Keep the normal suite fast and leave the
        // production clock and permission timeouts intact.
        private static void ExpiryCard(Workspace task)
        {
            Press(task,"打开详情 A");
            Check(SpinWait.SpinUntil(()=>task.AppWindows().Any(w=>((string)w["title"]).Contains("详情")),4500),
                "Expiry card did not open");
            var card=task.AppWindows().Single(w=>((string)w["title"]).Contains("详情"));
            task.SelectAppWindow((string)card["window_id"]);
            Check(task.IsAgent && ((string)task.Inspect(0)["text"]).Contains("卡片 A"),"Unexpected expiry task");
        }

        internal static int TicketExpiry()
        {
            using(var task=new Workspace(OptionsFor(ApplicationChannel.Drawing,true)))
            using(var edit=new Workspace(OptionsFor(ApplicationChannel.Drawing)))
            using(var menu=new Workspace(OptionsFor(ApplicationChannel.Drawing)))
            {
                ExpiryCard(edit);
                ExpiryCard(menu);
                Func<string> target=()=>(string)edit.KeyTargets().Single(k=>Equals(k["role"],"text"))["target_id"];
                Func<string> command=()=>(string)menu.MenuCommands().Single(c=>((string)c["label"]).Contains("确认名称"))["command_id"];
                string keyId=target(),menuId=command();
                var first=task.Capture(true);
                var timer=System.Diagnostics.Stopwatch.StartNew();
                Thread.Sleep(60600);
                bool reached=false;
                Fails(()=>task.Pointer(first.Ticket,"click",161,276,161,276,()=>{reached=true;return true;}),"frame_changed");
                Check(!reached && FindNode(task.Capture(),false)==new Point(161,276),"Expired frame dispatched");
                var next=task.Capture(true);
                task.Pointer(next.Ticket,"click",161,276,161,276);
                Check(FindNode(task.Capture(),true)==new Point(161,276),"New frame not accepted");
                Fails(()=>edit.AppKey(keyId,"insert_text","不应写入",()=>{reached=true;return true;}),"key_target");
                Fails(()=>menu.InvokeMenu(menuId,()=>{reached=true;return true;}),"menu");
                Check(!reached && ((string)edit.Inspect(0)["text"]).Contains("未命名") &&
                    !((string)menu.Inspect(0)["text"]).Contains("已确认"),"Expired edit or command reached app");
                Check(edit.AppKey(target(),"ctrl+a","") && edit.AppKey(target(),"insert_text","更新目标"),
                    "New edit not accepted");
                menu.InvokeMenu(command());
                Check(SpinWait.SpinUntil(()=>((string)menu.Inspect(0)["text"]).Contains("已确认 · 未命名"),3000) &&
                    ((string)edit.Inspect(0)["text"]).Contains("更新目标"),"Wrong command or target");
                Console.WriteLine("PASS real time expiry after "+timer.ElapsedMilliseconds+
                    " ms, old frame, edit and menu did not dispatch, fresh actions verified on separate tasks");
            }
            return 0;
        }

        internal static int Run()
        {
            CheckMetadata();
            ExternalProgram();
            AppMcp();
            Basic();
            CheckDialogs(true);
            CheckDialogs(false);
            foreach (var target in new[]{ApplicationChannel.CharacterMap, ApplicationChannel.FontSample})
            {
                try
                {
                    using(var w = new Workspace(OptionsFor(target)))
                    {
                        var page=w.Inspect(0);
                        Console.WriteLine("OBSERVED independent " + target + " controls=" + ((object[])page["controls"]).Length);
                        if (target==ApplicationChannel.CharacterMap)
                        {
                            w.Act(Control(page,null),"set_text","文档");
                            var test=(string)w.Inspect(0)["text"];
                            Check(test.Contains("文档"),"Character Map readback");
                            Console.WriteLine("PASS independent Windows character map readback, no need for a preview");
                        }
                        try
                        {
                            var f=w.Capture();
                            Console.WriteLine("OBSERVED " + target + " " + f.Width + "x" + f.Height);
                        }
                        catch(LiveFailure ex)
                        {
                            if (ex.Code!="pixels" || w.LastFrame!=null || !w.Valid) throw;
                            Console.WriteLine("OBSERVED independent " + target + " reported unavailable pixels, controls retained");
                        }
                    }
                }
                catch(LiveFailure ex)
                {
                    if (ex.Code!="running") throw;
                    Console.WriteLine("SKIP " + target + " already in use");
                }
            }
            return 0;
        }
    }
}
