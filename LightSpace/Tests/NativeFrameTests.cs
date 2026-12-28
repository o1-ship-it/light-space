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
        private static void NativeMarker(Frame frame,int color)
        {
            using (var input=new MemoryStream(frame.Png))
            using (var image=new Bitmap(input))
            {
                Check(image.Width>400 && image.Height>250,"Missing native client area");
                int[] xs={304,305,348,376,377},ys={114,115,138,169,170};
                foreach (int x in xs)
                foreach (int y in ys)
                {
                    bool inside=x>=305 && x<377 && y>=115 && y<170;
                    int pixel=image.GetPixel(x,y).ToArgb() & 0xffffff;
                    Check(pixel==(inside ? color : 0xf9ebd1),"Wrong native marker or client origin at "+x+","+y+
                        " value="+pixel.ToString("x6"));
                }
            }
        }

        // The direct process captures the whole window, including the
        // nonclient region. Find the marker independently of border DPI.
        private static void DirectMarker(Frame frame)
        {
            using (var input=new MemoryStream(frame.Png))
            using (var image=new Bitmap(input))
            {
                int hits=0;
                for (int y=0;y<image.Height;y++)
                for (int x=0;x<image.Width;x++)
                    if ((image.GetPixel(x,y).ToArgb() & 0xffffff)==0x197459) hits++;
                Check(hits==72*55,"Missing or incomplete marker in direct window");
            }
        }

        internal static int NativeFrames()
        {
            string home=AppDomain.CurrentDomain.BaseDirectory;
            var account=AgentIdentity.Load();
            using (var tree=new AgentFolder(account.Sid,Guid.NewGuid(),Guid.NewGuid(),true))
            {
                string path=Path.Combine(tree.Root,"FixtureNative.exe");
                CopyFixture(Path.Combine(home,"FixtureNative.exe"),path);
                foreach(bool independent in new[]{true,false})
                {
                    var direct=OptionsFor(path,true);
                    direct.UseAgent=independent;
                    using(var w=new Workspace(direct))
                    using(var watch=new UsageSample.ForegroundCheck(w))
                    {
                        Check(w.IsAgent==independent && !w.DrawForms,"Unexpected drawing or identity fallback");
                        try
                        {
                            var first=w.Capture();
                            DirectMarker(first);
                            File.WriteAllBytes(Path.Combine(home,"Direct-"+w.ExecutionIdentity+".png"),first.Png);
                            Console.WriteLine("OBSERVED direct "+w.ExecutionIdentity+" "+first.Width+"x"+first.Height);
                        }
                        catch(LiveFailure e)
                        {
                            if (e.Code!="pixels" || !independent || w.LastFrame!=null) throw;
                            Console.WriteLine("OBSERVED direct independent missing native pixels as reported");
                        }
                        Press(w,"纯色客户区");
                        Check(SpinWait.SpinUntil(()=>((object[])w.Inspect(0)["controls"]).Length==0,3000),
                            "Controls not hidden by the fixture");
                        Thread.Sleep(120);
                        Fails(()=>w.Capture(true),"pixels");
                        Check(w.LastFrame==null && w.Valid,"A nonempty title bar hid the missing client drawing");
                        Console.WriteLine("PASS uniform client with intact title bar refused "+w.ExecutionIdentity);
                    }
                }
                var options=OptionsFor(path,true);
                options.ManagedDrawing=true;
                using (var w=new Workspace(options))
                using (var watch=new UsageSample.ForegroundCheck(w))
                {
                    Check(w.IsAgent && w.DrawForms && w.ExecutionIdentity=="light_space_agent","Wrong execution identity");
                    var f=w.Capture(true);
                    File.WriteAllBytes(Path.Combine(home,"NativeStart.png"),f.Png);
                    NativeMarker(f,0x197459);
                    Fails(()=>w.Pointer(f.Ticket,"click",337,144,337,144,()=>false),"expired");
                    f=w.Capture(true);
                    NativeMarker(f,0x197459);
                    w.Pointer(f.Ticket,"click",337,144,337,144);
                    Fails(()=>w.Pointer(f.Ticket,"click",337,144,337,144),"frame_changed");
                    var changed=w.Capture();
                    File.WriteAllBytes(Path.Combine(home,"NativeChanged.png"),changed.Png);
                    NativeMarker(changed,0xba4e1e);
                    Check(((string)w.Inspect(0)["text"]).Contains("命中标记"),"Mouse location mismatch");
                    Console.WriteLine("PASS independent native client exact marker, click, changed pixels and readback");
                    Press(w,"打开对话框");
                    Map item=null;
                    Check(SpinWait.SpinUntil(delegate
                    {
                        item=w.AppWindows().SingleOrDefault(x=>Equals(x["title"],"原生确认框"));
                        return item!=null;
                    },4000),"Missing standard modal dialog");
                    Check(Equals(item["dialog"],true) && Equals(item["primary_process"],true),"Wrong dialog");
                    w.SelectAppWindow((string)item["window_id"]);
                    var dialog=w.Capture();
                    File.WriteAllBytes(Path.Combine(home,"NativeDialog.png"),dialog.Png);
                    var info=w.Inspect(0);
                    Check(((string)info["text"]).Contains("独立账户的原生提示") &&
                        ((object[])info["controls"]).Length==2 && dialog.Width>100 && dialog.Height>60 &&
                        !dialog.Png.SequenceEqual(changed.Png),"Missing native dialog content");
                    Console.WriteLine("PASS independent Win32 modal dialog observed in same task");
                    var first=((object[])info["controls"]).Cast<Map>().First();
                    w.Act((string)first["control_id"],"invoke","");
                    Check(SpinWait.SpinUntil(()=>w.AppWindows().Length==1,3500),"Dialog still open");
                    Fails(()=>w.Capture(),"choose_window");
                    w.SelectAppWindow((string)w.AppWindows().Single()["window_id"]);
                    NativeMarker(w.Capture(),0xba4e1e);
                    Press(w,"停止绘制");
                    Fails(()=>w.Capture(true),"pixels");
                    Check(w.LastFrame==null && w.Valid,"Stale native image");
                    Console.WriteLine("PASS closed dialog refused, main recovered, empty rendering refused");
                }
            }
            return 0;
        }
    }
}
