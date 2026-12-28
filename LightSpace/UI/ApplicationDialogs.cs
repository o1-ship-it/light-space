using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal sealed class AppCheckDialog : Sheet
    {
        internal AppCheckDialog(ApplicationCheck report,bool independent) : base("兼容检查",
            "只检查窗口、画面、控件、按键目标和菜单。不会调用命令或改写内容，也不会替助手申请权限。",
            "返回工作台",684,530)
        {
            Dismiss.Visible=false;
            CancelButton=Apply;
            int line=(H-198)/7;
            Row("执行身份",report.Identity,independent,0,line);
            Row("任务窗口",report.Windows,report.Located,1,line);
            Row("窗口画面",report.Image,report.Rendered,2,line);
            Row("可读控件",report.Controls,report.Readable,3,line);
            Row("画面操作",report.Pointer,report.MayTryPointer,4,line);
            Row("后台按键",report.Keys,report.HasKeys,5,line);
            Row("菜单命令",report.Menu,report.HasMenu,6,line);
            var next=Ui.TextLabel(this,report.Next,14,true,Ui.Deep);
            next.Place(24,H-112,W-48,48);
            Feedback.ForeColor=Ui.Muted;
            Feedback.Text="结果仅反映当前窗口检查时的状态。";
        }

        private void Row(string label,string result,bool ok,int index,int height)
        {
            int y=85+height*index;
            var row=this.Add(new Panel { BackColor=index%2==0 ? Ui.Paper : Color.White });
            row.Place(24,y,W-48,height);
            Ui.TextLabel(row,label,14,true,Ui.Ink).Place(14,0,93,height);
            Ui.TextLabel(row,result,14,false,ok ? Ui.Deep : Ui.Amber).Place(111,0,W-175,height);
        }
    }

    internal sealed class AppWindowDialog : Sheet
    {
        private readonly Map[] windows;
        private readonly ListBox list;
        internal string Selection { get; private set; }

        internal AppWindowDialog(Map[] values) : base("切换窗口",
            "同名窗口可按编号和进程区分。只切换本次任务的观察目标，不激活窗口。",
            "切换窗口",660,430)
        {
            windows = values;
            list = this.Add(new ListBox { IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle, Font = Ui.Face(15),
                HorizontalScrollbar = true, AccessibleName = "本次应用窗口" });
            list.Place(24,101,W-48,H-182);
            int current = -1;
            for(int i=0;i<values.Length;i++)
            {
                var entry=values[i];
                string name=new string(((string)entry["title"]).Where(c=>!Char.IsControl(c) &&
                    Char.GetUnicodeCategory(c)!=UnicodeCategory.Format).ToArray()).Trim();
                bool chosen=Equals(entry["selected"],true);
                if (chosen) current=i;
                string label=Equals(entry["primary_process"],true) ? "主进程" : "子进程";
                if (chosen) label+=" · 当前";
                if (Equals(entry["dialog"],true)) label+=" · 对话框";
                if (!Equals(entry["enabled"],true)) label+=" · 禁用";
                list.Items.Add("  #"+((int)entry["number"]).ToString("D2")+
                    "     "+label+"     "+(name.Length==0 ? "无标题" : name));
            }
            Feedback.ForeColor=Ui.Muted;
            Feedback.Text=values.Length==0 ? "当前没有可选窗口，请稍后重新查看。" :
                "共 "+values.Length+" 个可选窗口。编号仅在本任务中有效。";
            Apply.Enabled=false;
            list.SelectedIndexChanged+=delegate { Apply.Enabled=list.SelectedIndex>=0; };
            list.SelectedIndex=current;
            AcceptButton=null;
        }

        protected override void Commit()
        {
            if (list.SelectedIndex<0) return;
            Selection=(string)windows[list.SelectedIndex]["window_id"];
            DialogResult=DialogResult.OK;
        }
    }

    // Coordinates come from the operator's gesture inside this preview.
    // Letterboxing is excluded and only the Apply button can dispatch it.
    internal sealed class PointPreview : Control
    {
        private readonly Bitmap image;
        private bool drawing;
        private Point first, last;
        internal bool Ready { get; private set; }
        internal Point First { get { return first; } }
        internal Point Last { get { return last; } }
        internal event Action Changed;

        internal PointPreview(Frame frame)
        {
            DoubleBuffered=true;
            ResizeRedraw=true;
            BackColor=Ui.Hex(0xe6ecef);
            AccessibleName="待操作画面";
            using (var stream=new MemoryStream(frame.Png))
            using (var source=new Bitmap(stream)) image=new Bitmap(source);
        }

        internal Rectangle Fit()
        {
            int inset=Ui.U(6);
            double scale=Math.Min((Width-2.0*inset)/image.Width,(Height-2.0*inset)/image.Height);
            int w=Math.Max(1,(int)Math.Round(scale*image.Width)),h=Math.Max(1,(int)Math.Round(scale*image.Height));
            return new Rectangle((Width-w)/2,(Height-h)/2,w,h);
        }

        private bool MapPoint(Point p, out Point pixel)
        {
            var r=Fit();
            pixel=Point.Empty;
            if (!r.Contains(p)) return false;
            pixel=new Point(Math.Min(image.Width-1,(int)((p.X-r.X+.5)*image.Width/r.Width)),
                Math.Min(image.Height-1,(int)((p.Y-r.Y+.5)*image.Height/r.Height)));
            return true;
        }

        internal Point PreviewPoint(Point pixel)
        {
            var r=Fit();
            return new Point(r.X+(int)((pixel.X+.5)*r.Width/image.Width),r.Y+(int)((pixel.Y+.5)*r.Height/image.Height));
        }

        internal void Begin(Point location)
        {
            Ready=false;
            drawing=MapPoint(location,out first);
            last=first;
            Notify();
        }

        internal void Finish(Point location)
        {
            Ready=drawing && MapPoint(location,out last);
            drawing=false;
            Notify();
        }

        private void Notify()
        {
            Invalidate();
            if (Changed!=null) Changed();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button==MouseButtons.Left) Begin(e.Location);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!drawing) return;
            Point pixel;
            if (MapPoint(e.Location,out pixel)) {last=pixel; Invalidate();}
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button==MouseButtons.Left) Finish(e.Location);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            g.DrawImage(image,Fit(),0,0,image.Width,image.Height,GraphicsUnit.Pixel);
            if (!Ready && !drawing) return;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            var a=PreviewPoint(first);
            var b=PreviewPoint(last);
            using (var outline=new Pen(Color.White,Ui.U(5)))
            using (var color=new Pen(Ui.Hex(0xc9521b),Ui.U(2)))
            {
                var r=Ui.U(8);
                foreach(var pen in new[]{outline,color})
                {
                    if (a!=b)
                    {
                        pen.EndCap=LineCap.ArrowAnchor;
                        g.DrawLine(pen,a,b);
                        pen.EndCap=LineCap.Flat;
                        g.DrawEllipse(pen,b.X-r,b.Y-r,2*r,2*r);
                    }
                    g.DrawEllipse(pen,a.X-r,a.Y-r,2*r,2*r);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && image!=null) image.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class PointDialog : Sheet
    {
        private readonly PointPreview preview;
        private readonly Timer tick = new Timer { Interval=300 };
        private readonly Stopwatch elapsed = Stopwatch.StartNew();
        private readonly Frame frame;
        internal Point From { get {return preview.First;} }
        internal Point To { get {return preview.Last;} }
        private readonly ComboBox mode;
        internal string Gesture
        {
            get {return mode.SelectedIndex<=0 ? (From==To ? "click" : "drag") : Operation.Gestures[mode.SelectedIndex+1];}
        }
        internal static readonly string[] Modes={ "单击或拖动", "双击", "右键单击", "移到此处",
            "向上滚动一格", "向下滚动一格", "向左滚动一格", "向右滚动一格", "跨控件拖动" };

        internal PointDialog(Frame source) : base("画面操作",
            "默认在控件内拖动。「跨控件拖动」限同窗同进程的两个控件，不支持系统文件拖放。核对起点与终点后执行。",
            "执行一次",920,704)
        {
            if (!LiveCommon.IsId(source.Ticket)) throw new LiveFailure("scope");
            frame=source;
            Heading.Place(24,15,W-260,34);
            mode=Ui.Combo(this,Modes);
            mode.AccessibleName="指针动作";
            mode.Place(W-206,17,182,29);
            mode.SelectedIndexChanged+=delegate { UpdateState(); };
            preview=this.Add(new PointPreview(source));
            preview.Place(24,96,W-48,H-175);
            AcceptButton=null;
            preview.Changed+=UpdateState;
            tick.Tick+=delegate { UpdateState(); };
            tick.Start();
            UpdateState();
        }

        private void UpdateState()
        {
            bool expired=elapsed.ElapsedMilliseconds>=60000 || (DateTime.UtcNow-frame.At).TotalSeconds>=60;
            bool across=Gesture=="drag_across";
            bool wrong=preview.Ready && !Operation.ValidGesture(Gesture,From==To);
            Apply.Enabled=preview.Ready && !expired && !wrong;
            Feedback.ForeColor=expired || wrong ? Ui.Red : Ui.Deep;
            Feedback.Set(expired ? "画面已过期，请取消并重新取图。" :
                wrong ? (across ? "请从起始控件拖到同一窗口的另一个控件。" : "此动作只需一个位置，请重新单击选择。") :
                !preview.Ready ? "等待选择位置    ·    "+frame.Width+" × "+frame.Height :
                From==To ? (mode.SelectedIndex==0 ? "单击" : mode.Text)+"    ("+From.X+", "+From.Y+")" :
                (across ? "跨控件拖动" : "拖动")+"    ("+From.X+", "+From.Y+")    →    ("+To.X+", "+To.Y+")");
        }

        protected override void Commit()
        {
            UpdateState();
            if (Apply.Enabled) DialogResult=DialogResult.OK;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tick.Dispose();
            base.Dispose(disposing);
        }
    }
}
