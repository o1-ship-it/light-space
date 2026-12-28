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

        internal static int Qt()
        {
            var account=AgentIdentity.Load();
            string home=AppDomain.CurrentDomain.BaseDirectory;
            string tests=Path.GetFullPath(Path.Combine(home,@"..\..\LightSpace\Tests"));
            int failures=0;
            using(var tree=new AgentFolder(account.Sid,Guid.NewGuid(),Guid.NewGuid(),true))
            {
                string path=Path.Combine(tree.Root,"FixtureQt.exe");
                CopyFixture(Path.Combine(home,"FixtureQt.exe"),path);
                CopyFixture(Path.Combine(tests,"QtDrawing.py"),Path.Combine(tree.Root,"QtDrawing.py"));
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
