using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal static partial class ApplicationTests
    {
        private static void CopyFixture(string source,string dest)
        {
            using(var src=File.OpenRead(source))
            using(var dst=new FileStream(dest,FileMode.CreateNew,FileAccess.Write)) src.CopyTo(dst);
        }

        private static void CheckQt(string path,bool independent,bool adapter=false)
        {
            var settings=OptionsFor(path,true);
            settings.UseAgent=independent;
            settings.FrameworkMessages=true;
            using(var w=new Workspace(settings))
            using(var watch=new UsageSample.ForegroundCheck(w))
            {
                var report=w.Inspect(0);
                var controls=((object[])report["controls"]).Cast<Map>().ToArray();
                Check(!Wire.Encode(report).Contains("PRIVATE-SYNTHETIC"),"Qt password leak");
                Console.WriteLine("QT "+w.ExecutionIdentity+" controls "+controls.Length+" "+report["text"]);
                Check(controls.Count(x=>Equals(x["action"],"set_text"))==1 &&
                    controls.Count(x=>Equals(x["name"],"确认名称"))==1,"Qt accessible controls");
                {
                    w.Act(Control(report,null),"set_text","线路二");
                    Press(w,"确认名称");
                    Check(SpinWait.SpinUntil(()=>((string)w.Inspect(0)["text"]).Contains("已确认 线路二"),4000),"Missing Qt effect");
                    Console.WriteLine("PASS "+w.ExecutionIdentity+" Qt button, text, readback");
                }
                Frame f;
                try { f=w.Capture(true); }
                catch (LiveFailure ex)
                {
                    if (adapter || !independent || ex.Code!="pixels" || w.LastFrame!=null) throw;
                    Console.WriteLine("OBSERVED "+w.ExecutionIdentity+" Qt no reliable pixels, explicit refusal");
                    return;
                }
                // Wait only by observing. Do not replay a gesture if the Qt
                // button still animates or if the destination is uncertain.
                bool stable=false;
                for (int attempt=0;attempt<8;attempt++)
                {
                    Thread.Sleep(220);
                    var next=w.Capture(true);
                    stable=next.Png.SequenceEqual(f.Png);
                    f=next;
                    if (stable) break;
                }
                Check(stable,"Qt never produced a stable test frame");
                if (adapter) Check(f.Width==680 && f.Height==440,"Wrong Qt client bounds");
                string folder=AppDomain.CurrentDomain.BaseDirectory;
                File.WriteAllBytes(Path.Combine(folder,"Qt-"+w.ExecutionIdentity+".png"),f.Png);
                int min=Int32.MaxValue,max=-1,low=Int32.MaxValue,high=-1;
                using(var input=new MemoryStream(f.Png))
                using(var image=new Bitmap(input))
                {
                    for (int y=70;y<image.Height;y++)
                    for (int x=50;x<image.Width;x++)
                        if ((image.GetPixel(x,y).ToArgb()&0xffffff)==0x147d70)
                        {
                            min=Math.Min(x,min); max=Math.Max(x,max);
                            low=Math.Min(y,low); high=Math.Max(y,high);
                        }
                }
                Check(max-min>35 && high-low>35,"Qt canvas not rendered");
                int a=(min+max+1)/2,b=(low+high+1)/2;
                // The synthetic password box and the ordinary input do not
                // have their own HWND. Test their UIA geometry as well.
                Console.WriteLine("Qt stable test image, checking masked and editable fields.");
                Fails(()=>w.Pointer(f.Ticket,"click",a,b-155,a,b-155),"point");
                f=w.Capture(true);
                Fails(()=>w.Pointer(f.Ticket,"click",a+420,b-155,a+420,b-155),"point");
                f=w.Capture(true);
                Console.WriteLine("Qt fields excluded, drag from "+a+","+b);
                w.Pointer(f.Ticket,"drag",a,b,a+110,b+40);
                Thread.Sleep(180);
                var result=w.Capture();
                File.WriteAllBytes(Path.Combine(folder,"Qt-after-"+w.ExecutionIdentity+".png"),result.Png);
                using(var stream=new MemoryStream(result.Png))
                using(var image=new Bitmap(stream))
                    Check((image.GetPixel(a+110,b+40).ToArgb()&0xffffff)==0xcb5b2c,"Qt did not accept drag");
                Check(((string)w.Inspect(0)["text"]).Contains("225,155"),"Qt drag was not applied");
                Console.WriteLine("PASS "+w.ExecutionIdentity+" Qt editable areas refused, drag, readback and exact destination pixels");
            }
        }

        private static void GuardedQt(string path, string home)
        {
            var options=OptionsFor(path);
            options.FrameworkMessages=true;
            using(var app=new Workspace(options))
            using(var watch=new UsageSample.ForegroundCheck(app))
            {
                Check(app.IsAgent && (app.Available & Rights.Press)!=0,"Missing private Qt task");
                Thread.Sleep(1000);
                string log=Path.Combine(home,"press.txt");
                var nested=app.Inspect(0);
                var encoded=Wire.Encode(nested);
                Check(((object[])nested["controls"]).Cast<Map>().Count(r=>Equals(r["name"],"Panel child") &&
                    Equals(r["action"],"invoke"))==1 && !encoded.Contains("PANEL-SECRET-SYNTHETIC") &&
                    !encoded.Contains("Hidden subcommand"),"Unsafe or inaccessible Qt layout panel");
                Check(((string)nested["text"]).Contains("Selected QA model") &&
                    !encoded.Contains("COMBO-SECRET-SYNTHETIC") && !encoded.Contains("Hidden QA model"),
                    "Missing or unsafe Qt choice");
                Console.WriteLine("PASS anonymous Qt layout, masked and named parent guards");
                Func<string,Map[]> find=label=>((object[])app.Inspect(0)["controls"]).Cast<Map>()
                    .Where(c=>Equals(c["name"],label) && Equals(c["role"],"checkbox")).ToArray();
                foreach(var label in new[]{"Covered tool","Same label"})
                {
                    var rows=find(label);
                    Check(rows.Length==(label=="Same label"?2:1),"Provider did not expose "+label);
                    if (rows.Length>1) Check(rows.All(r=>!r.ContainsKey("press_candidate")),"Ambiguous hint");
                    else Check(Equals(Wire.Field(rows[0],"press_candidate"),true),"Missing covered candidate");
                    bool denied=false;
                    try { app.Act((string)rows[0]["control_id"],"press","",()=>true); }
                    catch(LiveFailure ex) { denied=ex.Code=="press_target"; }
                    Check(denied && !File.Exists(log),"Unexpected input: "+label);
                    Console.WriteLine("PASS "+label+" refused and zero application press events");
                }
                Action<string> layout=action=>{
                    var ack=Path.Combine(home,action+".ack");
                    File.WriteAllText(Path.Combine(home,action+".request"),"");
                    Check(SpinWait.SpinUntil(()=>File.Exists(ack),2000),"No layout acknowledgement");
                    File.Delete(ack);
                };
                // A fast move during the very last authorization round trip
                // must fail on identity/hit checks, without relying on timeout.
                foreach(int trial in new[]{3,4,5})
                {
                    int stage=Math.Min(trial,4);
                    long elapsed=-1;
                    layout("hide");
                    var exposed=find("Covered tool").Single();
                    Check(Equals(Wire.Field(exposed,"press_candidate"),true),"Missing exposed candidate");
                    int round=0;
                    bool stopped=false;
                    try { app.Act((string)exposed["control_id"],"press","",delegate {
                        if (++round==stage)
                        {
                            var timer=Stopwatch.StartNew();
                            layout("show");
                            if (trial==5) Thread.Sleep(300);
                            elapsed=timer.ElapsedMilliseconds;
                        }
                        return true;
                    }); }
                    catch(LiveFailure ex) { stopped=ex.Code==(trial==5?"stale":"press_target"); }
                    Console.WriteLine("Overlay at confirmation {0} took {1} ms, delivered {2}",stage,elapsed,File.Exists(log));
                    Check((trial==5 || elapsed>=0 && elapsed<200) && stopped && round==stage && !File.Exists(log),"Layout race at "+stage);
                    Console.WriteLine("PASS overlay during confirmation "+stage+", zero press events");
                }
                foreach (int stage in new[]{3,4})
                {
                    var original=find("Allowed tool").Single();
                    Check(Equals(original["value"],"未选中"),"Initial toggle state");
                    int changes=0;
                    bool rejected=false;
                    try { app.Act((string)original["control_id"],"press","",delegate {
                        if (++changes==stage)
                        {
                            var timer=Stopwatch.StartNew();
                            layout("check");
                            Check(timer.ElapsedMilliseconds<200,"Toggle control test exceeded time budget");
                        }
                        return true;
                    }); }
                    catch(LiveFailure ex) { rejected=ex.Code=="stale"; }
                    Check(rejected && changes==stage && !File.Exists(log) &&
                        Equals(find("Allowed tool").Single()["value"],"已选中"),"Reversed a changed toggle");
                    Console.WriteLine("PASS app changed state during confirmation, preserved selection and zero press events");
                    layout("reset");
                }
                foreach (string change in new[]{"replace","duplicate"})
                {
                    var target=find("Allowed tool").Single();
                    int stage=0;
                    bool stopped=false;
                    long elapsed=-1;
                    try
                    {
                        app.Act((string)target["control_id"],"press","",delegate {
                            if (++stage==4)
                            {
                                var timer=Stopwatch.StartNew();
                                layout(change);
                                elapsed=timer.ElapsedMilliseconds;
                            }
                            return true;
                        });
                    }
                    catch (LiveFailure ex) { stopped=ex.Code=="stale" || ex.Code=="press_target"; }
                    Check(stage==4 && elapsed>=0 && elapsed<200 && stopped && !File.Exists(log),
                        "Fourth confirmation changed the target: "+change);
                    var shown=find("Allowed tool");
                    Check(shown.Length==(change=="replace"?1:2) && shown.All(x=>Equals(x["value"],"未选中")),
                        "Wrong button state after "+change);
                    if (change=="duplicate") layout("single");
                    Console.WriteLine("PASS {0} at final confirmation in {1} ms, zero press events",change,elapsed);
                }
                var expiring=find("Allowed tool").Single();
                Check(Equals(Wire.Field(expiring,"press_candidate"),true),"Missing candidate hint");
                Thread.Sleep(24500);
                int calls=0;
                bool expired=false;
                try { app.Act((string)expiring["control_id"],"press","",delegate {
                    if (++calls==4) Thread.Sleep(6000);
                    return true;
                }); }
                catch(LiveFailure ex) { expired=ex.Code=="stale"; }
                Check(expired && calls==4 && !File.Exists(log),"Late acknowledgement did not block input");
                Console.WriteLine("PASS ID expired during final confirmation, zero press events");
                var accepted=find("Allowed tool").Single();
                app.Act((string)accepted["control_id"],"press","",()=>true);
                Thread.Sleep(400);
                var state=find("Allowed tool").Single()["value"];
                var events=File.Exists(log) ? File.ReadAllText(log).Trim() : "";
                Console.WriteLine("Positive control state "+state+", press events "+events.Replace("\n"," / "));
                // QApplication observes the dispatch to QWindow and then the
                // receiving QWidget. Require exactly one of each, in order.
                Check(Equals(state,"已选中") &&
                    events.Replace("\r","")=="QWidgetClassWindow\nAllowed tool","No unique delivery");
                Console.WriteLine("PASS positive Qt control inside ancestor group delivered once");
                layout("hide");
                var unblocked=find("Covered tool").Single();
                app.Act((string)unblocked["control_id"],"press","",()=>true);
                Thread.Sleep(400);
                Check(Equals(find("Covered tool").Single()["value"],"已选中") &&
                    File.ReadAllText(log).Trim().Replace("\r","")==events.Replace("\r","")+"\nQWidgetClassWindow\nCovered tool",
                    "Previously covered control not uniquely delivered");
                Console.WriteLine("PASS same control delivered once after cover removal");
                AccessibleGuards(app,home,layout);
            }
        }

        private static void AccessibleGuards(Workspace app,string home,Action<string> layout)
        {
            layout("guard-start");
            Func<string> edit=()=> (string)((object[])app.Inspect(0)["controls"]).Cast<Map>()
                .Single(c=>Equals(c["action"],"set_text") && Equals(c["value"],"stable"))["control_id"];
            Func<string> state=()=>{
                layout("guard-status");
                return File.ReadAllText(Path.Combine(home,"guard-state.txt"));
            };
            int failures=0;
            foreach(string action in new[]{"mask","lock","change","caption","after"})
            {
                layout("guard-reset");
                bool button=action=="caption";
                string id=button ? Control(app.Inspect(0),"Guard action") : edit();
                int checks=0;
                string result="delivered";
                Action attempt=()=>app.Act(id,button ? "invoke" : "set_text",button ? "" : "verified",()=>{
                    if (++checks==2) layout("guard-"+action);
                    return true;
                });
                try { attempt(); }
                catch(LiveFailure ex) { result=ex.Code; }
                // Qt's InvokePattern may use animateClick, with a delayed signal.
                if (button) Thread.Sleep(400);
                string observed=state();
                string expected=action=="after" ? "1 0 written" : action=="change" ? "0 0 changed" : "0 0 initial";
                bool ok=checks==2 && result==(action=="after" ? "result" : "stale") && observed==expected;
                if (!ok) failures++;
                Console.WriteLine("{0} UIA {1}, confirms={2}, outcome={3}, changes/clicks/content={4}",
                    ok ? "PASS":"FAIL",action,checks,result,observed);
                Fails(attempt,"stale");
            }
            layout("guard-reset");
            app.Act(edit(),"set_text","verified");
            Press(app,"Guard action");
            Check(SpinWait.SpinUntil(()=>state()=="1 1 written",3000),"Expected single Qt edit and invocation");
            Console.WriteLine("PASS ordinary Qt edit and invoke delivered once each");
            Check(failures==0,"Unexpected UIA guard outcomes "+failures);
        }

        internal static int Qt(bool guards=false)
        {
            var account=AgentIdentity.Load();
            string home=AppDomain.CurrentDomain.BaseDirectory;
            string tests=Path.GetFullPath(Path.Combine(home,@"..\..\LightSpace\Tests"));
            int failures=0;
            using(var tree=new AgentFolder(account.Sid,Guid.NewGuid(),Guid.NewGuid(),true))
            {
                string path=Path.Combine(tree.Root,"FixtureQt.exe");
                CopyFixture(Path.Combine(home,"FixtureQt.exe"),path);
                CopyFixture(Path.Combine(tests,guards?"QtPress.py":"QtDrawing.py"),Path.Combine(tree.Root,"QtDrawing.py"));
                var start=new ProcessStartInfo("python","-I -B \""+Path.Combine(tests,"PrepareQt.py")+"\" \""+tree.Root+"\"")
                    { UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=tests,RedirectStandardOutput=true,RedirectStandardError=true };
                using(var build=Process.Start(start))
                {
                    var error=build.StandardError.ReadToEndAsync();
                    var log=build.StandardOutput.ReadToEndAsync();
                    if (!build.WaitForExit(700000)) {build.Kill();throw new TimeoutException();}
                    Console.WriteLine(log.Result+error.Result);
                    Check(build.ExitCode==0,"Qt fixture setup failed");
                }
                if (guards) { GuardedQt(path,tree.Home); return 0; }
                foreach(bool independent in new[]{true,false})
                {
                    try {CheckQt(path,independent);}
                    catch(Exception ex){failures++;Console.WriteLine("FAIL "+independent+" "+
                        (ex is LiveFailure ? ((LiveFailure)ex).Code : "")+" "+ex);}
                }
                // Retain the unmodified direct-rendering test above. Then opt in
                // only for the independent account and require real client pixels.
                CopyFixture(Path.GetFullPath(Path.Combine(tests,"..","Adapters","qt_widgets.py")),Path.Combine(tree.Root,"qt_widgets.py"));
                Console.WriteLine("Testing optional cooperative Qt renderer");
                try {CheckQt(path,true,true);}
                catch(Exception ex){failures++;Console.WriteLine("FAIL cooperative Qt "+
                    (ex is LiveFailure ? ((LiveFailure)ex).Code : "")+" "+ex);}
                string diagnostic=Path.Combine(tree.Home,"qt-fixture.txt");
                if (failures!=0 && File.Exists(diagnostic))
                    using(var input=new FileStream(diagnostic,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                    using(var log=new StreamReader(input)) Console.WriteLine(log.ReadToEnd());
            }
            return failures==0 ? 0 : 1;
        }
    }
}
