using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal sealed class AppOverview
    {
        internal Frame Picture;
        internal Map[] Windows, Regions;
        internal string Layout;
        internal int Offset, Total;

        internal object ForClient()
        {
            int end=Offset+Windows.Length;
            return Wire.Image(Picture.Png,new { layout=Layout, width=Picture.Width, height=Picture.Height,
                capturedUtc=Picture.At.ToString("o"), windows=Windows, regions=Regions, total=Total,
                offset=Offset, nextOffset=end<Total ? (int?)end : null,
                hint="只包含本次任务的窗口，按顺序分别取图，可能有缺图。总览不能操作。选窗后重新获取画面或控件。" });
        }
    }

    internal sealed partial class NativeSurface
    {
        private sealed class Layer : IDisposable
        {
            internal Bitmap Image;
            internal Rect Bounds;
            internal Rectangle Target;
            internal Map Item;
            public void Dispose() { if (Image!=null) Image.Dispose(); }
        }

        private bool LayerBound(string id,IntPtr h)
        {
            if (SameWindowTitle(titleBindings[id]) && GetProp(h,pageMark)==stamps[h]) return true;
            // Once the document changed, restoring the title must not revive
            // this row's selector. The page mark is removed by ClearWindows.
            pages.Remove(id);
            titleBindings.Remove(id);
            return false;
        }

        // Only called on the single pipe worker. Pin the page stamp, never
        // change the logical selection and never read the physical screen.
        private void CaptureLayer(Layer layer,int maxArea,Action authorize)
        {
            IntPtr original=window;
            string id=(string)layer.Item["window_id"];
            var h=pages[id];
            if (!Own(h) || GetProp(h,pageMark)!=stamps[h] ||
                (h==original ? !Tagged(h) : !Tag(h))) return;
            window=h;
            try
            {
                Rect before,after;
                if (!FrameBounds(out before)) return;
                long width=(long)before.Right-before.Left, height=(long)before.Bottom-before.Top;
                if (width>0 && height>0 && width<=4096 && height<=4096) layer.Bounds=before;
                var frame=Capture(delegate {
                    if (authorize!=null) authorize();
                    if (!LayerBound(id,h)) throw new LiveFailure("frame_changed");
                });
                try
                {
                    if (!LayerBound(id,h) || !FrameBounds(out after) || !SameRect(before,after) ||
                        before.Right-before.Left!=frame.Width || before.Bottom-before.Top!=frame.Height) return;
                    layer.Bounds=before;
                    // The full task can have 32 windows. Bound the aggregate
                    // retained RGB memory independently of their source sizes.
                    if (frame.Width*frame.Height>maxArea)
                    {
                        double factor=Math.Sqrt((double)maxArea/(frame.Width*frame.Height));
                        layer.Image=new Bitmap(frame,Math.Max(1,(int)(frame.Width*factor)),
                            Math.Max(1,(int)(frame.Height*factor)));
                    }
                    else
                    {
                        layer.Image=frame;
                        frame=null;
                    }
                }
                finally { if (frame!=null) frame.Dispose(); }
            }
            finally
            {
                window=original;
                if (h!=original)
                {
                    if (Tagged(h)) RemoveProp(h,mark);
                    tagged.Remove(h);
                }
            }
        }

        private static Size PlaceLayers(Layer[] layers,bool stack)
        {
            if (!stack)
            {
                int columns=layers.Length==1 ? 1 : layers.Length<=4 ? 2 : 3;
                int width=1200/columns, height=columns==1 ? 745 : columns==2 ? 402 : 299;
                for (int i=0;i<layers.Length;i++)
                    layers[i].Target=new Rectangle((i%columns)*width+8,(i/columns)*height+8,width-16,height-16);
                return new Size(1200,height*((layers.Length+columns-1)/columns));
            }
            var good=layers.Where(l=>l.Bounds.Right>l.Bounds.Left && l.Bounds.Bottom>l.Bounds.Top).ToArray();
            int left=good.Min(l=>l.Bounds.Left), top=good.Min(l=>l.Bounds.Top);
            long dx=(long)good.Max(l=>l.Bounds.Right)-left,dy=(long)good.Max(l=>l.Bounds.Bottom)-top;
            if (dx<1 || dy<1 || dx>65535 || dy>65535) throw new LiveFailure("overview");
            double scale=Math.Min(1.0,Math.Min(1168.0/dx,768.0/dy));
            foreach(var l in good) l.Target=new Rectangle(16+(int)((l.Bounds.Left-left)*scale),
                16+(int)((l.Bounds.Top-top)*scale),Math.Max(1,(int)((l.Bounds.Right-l.Bounds.Left)*scale)),
                Math.Max(1,(int)((l.Bounds.Bottom-l.Bounds.Top)*scale)));
            return new Size(32+(int)Math.Ceiling(dx*scale),32+(int)Math.Ceiling(dy*scale));
        }

        private static void DrawLayers(Graphics g,Layer[] layers,bool stack)
        {
            g.Clear(Color.FromArgb(227,236,239));
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            using (var font=new Font("Microsoft YaHei UI",16,FontStyle.Bold,GraphicsUnit.Pixel))
            using (var ink=new SolidBrush(Color.FromArgb(31,58,72)))
            using (var accent=new SolidBrush(Color.FromArgb(10,115,99)))
            using (var outline=new Pen(Color.FromArgb(115,148,155)))
            {
                for (int i=layers.Length-1;i>=0;i--)
                {
                    var layer=layers[i];
                    var box=layer.Target;
                    if (stack)
                    {
                        if (layer.Image!=null)
                        {
                            g.DrawImage(layer.Image,box);
                            g.DrawRectangle(outline,box);
                        }
                        else if (!box.IsEmpty)
                        {
                            // Don't make a missing front window look transparent.
                            g.FillRectangle(Brushes.WhiteSmoke,box);
                            g.DrawRectangle(outline,box);
                            if (box.Width>130 && box.Height>36) g.DrawString("未取得有效画面",font,ink,box.X+5,box.Y+4);
                        }
                        continue;
                    }
                    bool selected=Equals(layer.Item["selected"],true);
                    g.FillRectangle(Brushes.White,box);
                    g.FillRectangle(selected ? accent : ink,box.X,box.Y,box.Width,34);
                    string tag="#"+((int)layer.Item["number"]).ToString("D2")+
                        (selected ? "    当前窗口" : "")+
                        (Equals(layer.Item["primary_process"],true) ? "    主进程" : "    子进程");
                    g.DrawString(tag,font,Brushes.White,box.X+12,box.Y+5);
                    if (layer.Image==null)
                    {
                        g.DrawString("未取得有效画面",font,ink,box.X+16,box.Y+54);
                        continue;
                    }
                    int w=layer.Image.Width,h=layer.Image.Height;
                    double k=Math.Min((box.Width-14.0)/w,(box.Height-48.0)/h);
                    int destW=Math.Max(1,(int)(w*k)),destH=Math.Max(1,(int)(h*k));
                    g.DrawImage(layer.Image,new Rectangle(box.X+(box.Width-destW)/2,
                        box.Y+34+(box.Height-34-destH)/2,destW,destH));
                }
            }
        }

        internal void Overview(Map reply,string layout,int offset,Action authorize)
        {
            bool desktop=layout=="desktop";
            if (desktop ? offset!=0 : layout!="tiles" && layout!="stack") throw new LiveFailure("scope");
            Disarm();
            var watch=Stopwatch.StartNew();
            var list=ListAppWindows();
            if (offset<0 || offset>=list.Length) throw new LiveFailure("window_id");
            var layers=list.Skip(offset).Take(desktop ? 32 : 6).Select(item=>new Layer { Item=item }).ToArray();
            int maxArea=13200000/layers.Length;
            try
            {
                foreach(var layer in layers)
                {
                    if (watch.ElapsedMilliseconds>=7600) break;
                    try { CaptureLayer(layer,maxArea,authorize); }
                    catch (LiveFailure ex)
                    {
                        if (ex.Code!="pixels" && ex.Code!="qt_pixels" && ex.Code!="frame_size" &&
                            ex.Code!="window" && ex.Code!="choose_window" &&
                            ex.Code!="frame_changed" && ex.Code!="timeout") throw;
                    }
                }
                if (!layers.Any(l=>l.Image!=null)) throw new LiveFailure("overview");
                bool stack=layout!="tiles";
                var size=PlaceLayers(layers,stack);
                using (var bitmap=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppRgb))
                {
                    using (var g=Graphics.FromImage(bitmap)) DrawLayers(g,layers,stack);
                    reply["width"]=size.Width;
                    reply["height"]=size.Height;
                    reply["pixels"]=AgentProtocol.PackPixels(size,bitmap);
                }
                reply["windows"]=layers.Select(l=>l.Item).ToArray();
                reply["total"]=list.Length;
                reply["regions"]=layers.Select(l=>new { number=l.Item["number"], captured=l.Image!=null,
                    x=l.Target.X,y=l.Target.Y,width=l.Target.Width,height=l.Target.Height }).ToArray();
            }
            finally { foreach(var layer in layers) layer.Dispose(); }
        }
    }

    internal sealed partial class RemoteSurface
    {
        internal AppOverview Overview(string layout,int offset,Func<bool> confirm=null)
        {
            var reply=PictureRequest(new Map {{"op","overview"},{"layout",layout},{"offset",offset}},confirm);
            AgentProtocol.Keys(reply,"ok","width","height","pixels","total","windows","regions");
            int w=AgentProtocol.Number(reply["width"],1,1200),h=AgentProtocol.Number(reply["height"],1,804);
            var windows=WindowList(reply["windows"]);
            int total=AgentProtocol.Number(reply["total"],1,32);
            int count=layout=="desktop" ? 32 : 6;
            var entries=AgentProtocol.Items(reply["regions"],count);
            AgentProtocol.Check(windows.Length>0 && windows.Length==entries.Length &&
                entries.Length==Math.Min(count,total-offset));
            var regions=new Map[entries.Length];
            for (int i=0;i<entries.Length;i++)
            {
                var region=regions[i]=entries[i] as Map;
                AgentProtocol.Keys(region,"number","captured","x","y","width","height");
                AgentProtocol.Check(Equals(windows[i]["number"],region["number"]));
                int min=AgentProtocol.Flag(region["captured"]) || layout=="tiles" ? 1 : 0;
                int x=AgentProtocol.Number(region["x"],0,w),y=AgentProtocol.Number(region["y"],0,h);
                AgentProtocol.Number(region["width"],min,w-x);
                AgentProtocol.Number(region["height"],min,h-y);
            }
            using (var bitmap=AgentProtocol.UnpackPixels(new Size(w,h),reply["pixels"]))
                return new AppOverview { Picture=new Frame(bitmap,"任务窗口总览",layout=="tiles" ? "平铺" : layout=="desktop" ? "任务全景" : "层叠"),
                    Windows=windows,Regions=regions,Layout=layout,Offset=offset,Total=total };
        }
    }
}
