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

        private static void CheckFrameCodec()
        {
            var size=new Size(2582,1390);
            Check(AgentProtocol.FitsFrame(2750,1600) && !AgentProtocol.FitsFrame(2751,1600) &&
                  !AgentProtocol.FitsFrame(4097,1) && !AgentProtocol.FitsFrame(1,0) &&
                  !AgentProtocol.FitsFrame(Int32.MaxValue,Int32.MaxValue),"Frame guard");
            using(var image=new Bitmap(size.Width,size.Height,System.Drawing.Imaging.PixelFormat.Format32bppRgb))
            {
                using(var g=Graphics.FromImage(image)) g.Clear(Color.FromArgb(12,45,90));
                image.SetPixel(0,0,Color.Red);
                image.SetPixel(size.Width-1,size.Height-1,Color.Blue);
                var data=AgentProtocol.PackPixels(size,image);
                using(var copy=AgentProtocol.UnpackPixels(size,data))
                {
                    Check(copy.Size==size && copy.GetPixel(0,0).ToArgb()==Color.Red.ToArgb() &&
                          copy.GetPixel(0,7).ToArgb()==Color.FromArgb(12,45,90).ToArgb() &&
                          copy.GetPixel(size.Width-1,size.Height-1).ToArgb()==Color.Blue.ToArgb() &&
                          AgentProtocol.PixelDigest(image).SequenceEqual(AgentProtocol.PixelDigest(copy)),
                          "QHD pixels changed in transit");
                    copy.SetPixel(0,7,Color.Green);
                    Check(!AgentProtocol.PixelDigest(image).SequenceEqual(AgentProtocol.PixelDigest(copy)),
                        "Missed a changed pixel");
                }
                foreach(var wrong in new[]{new Size(0,1390),new Size(2582,1389),new Size(2582,1391),new Size(4096,4096)})
                {
                    try
                    {
                        using(AgentProtocol.UnpackPixels(wrong,data)) throw new InvalidOperationException("Accepted wrong size");
                    }
                    catch(InvalidDataException) {}
                }

                // A noisy, valid-sized image cannot consume arbitrary pipe space.
                var rect=new Rectangle(Point.Empty,size);
                var bits=image.LockBits(rect,System.Drawing.Imaging.ImageLockMode.WriteOnly,image.PixelFormat);
                try
                {
                    var random=new Random(570);
                    var row=new byte[size.Width*4];
                    for(int y=0;y<size.Height;y++)
                    {
                        random.NextBytes(row);
                        System.Runtime.InteropServices.Marshal.Copy(row,0,IntPtr.Add(bits.Scan0,bits.Stride*y),row.Length);
                    }
                }
                finally { image.UnlockBits(bits); }
                bool bounded=false;
                try { AgentProtocol.PackPixels(size,image); }
                catch(LiveFailure ex) { bounded=ex.Code=="frame_bytes"; }
                Check(bounded,"Noisy frame escaped the original compressed limit");
            }
            Console.WriteLine("PASS QHD codec and bounded size, digest, decompression and wire");
        }

        internal static int NativeFrames()
        {
            CheckFrameCodec();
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
                    Press(w,"切换大画面");
                    var large=w.Capture(true);
                    Check(large.Width*large.Height>2200000,"Large fixture did not grow");
                    NativeMarker(large,0x197459);
                    Console.WriteLine("PASS independent large synthetic native client "+large.Width+"x"+large.Height);
                    Press(w,"切换大画面");
                    Fails(()=>w.Pointer(large.Ticket,"click",337,144,337,144),"frame_changed");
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
