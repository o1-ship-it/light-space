using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    // A derived diagram of the read-only control list. It never dispatches
    // events to the application, even if the user double clicks a box.
    internal sealed class ControlMap : Control
    {
        private sealed class RegionItem
        {
            internal int Row;
            internal Rectangle Bounds;
        }
        private readonly RegionItem[] regions;
        private readonly Size extent;
        private readonly ListBox list;
        private readonly Map[] items;
        internal ControlMap(Map layout,Map[] controls,ListBox choices)
        {
            list=choices;
            items=controls;
            extent=new Size((int)layout["width"],(int)layout["height"]);
            regions=((object[])layout["regions"]).Cast<Map>().Select(r=>new RegionItem {
                Row=(int)r["index"], Bounds=new Rectangle((int)r["x"],(int)r["y"],(int)r["width"],(int)r["height"])
            }).OrderByDescending(r=>(long)r.Bounds.Width*r.Bounds.Height).ToArray();
            DoubleBuffered=true;
            ResizeRedraw=true;
            TabStop=false;
            BackColor=Ui.Paper;
            AccessibleName="控件位置示意，仅用于选择";
            list.SelectedIndexChanged+=delegate { Invalidate(); };
        }

        private Rectangle ScaleBox(Rectangle b)
        {
            int pad=Ui.U(11);
            double k=Math.Max(0,Math.Min((Width-2.0*pad)/extent.Width,(Height-2.0*pad)/extent.Height));
            return new Rectangle((int)Math.Round((Width-extent.Width*k)/2+b.Left*k),
                (int)Math.Round((Height-extent.Height*k)/2+b.Top*k),
                Math.Max(1,(int)Math.Round(b.Width*k)),Math.Max(1,(int)Math.Round(b.Height*k)));
        }

        internal Rectangle RegionFor(int row)
        {
            var item=regions.FirstOrDefault(r=>r.Row==row);
            return item==null ? Rectangle.Empty : ScaleBox(item.Bounds);
        }

        internal void Pick(Point p)
        {
            var rows=regions.Where(r=>ScaleBox(r.Bounds).Contains(p)).Reverse().Select(r=>r.Row).ToArray();
            if (rows.Length==0) return;
            int current=Array.IndexOf(rows,list.SelectedIndex);
            list.SelectedIndex=rows[(current+1)%rows.Length];
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button==MouseButtons.Left) Pick(e.Location);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g=e.Graphics;
            var canvas=ScaleBox(new Rectangle(Point.Empty,extent));
            using (var outline=new Pen(Ui.Border))
            {
                g.FillRectangle(Brushes.White,canvas);
                g.DrawRectangle(outline,canvas);
            }
            foreach(var group in regions.GroupBy(r=>r.Bounds).OrderBy(gr=>gr.Any(r=>r.Row==list.SelectedIndex)))
            {
                bool selected=group.Any(r=>r.Row==list.SelectedIndex);
                int row=selected ? list.SelectedIndex : group.First().Row;
                int n=group.Count();
                var area=ScaleBox(group.Key);
                var tag=(row+1).ToString("D2");
                var name=(string)items[row]["name"];
                if (n>1 && !selected) name="共 "+n+" 项";
                Color ink=selected ? Color.White : Ui.Deep;
                using(var brush=new SolidBrush(selected ? Ui.Accent : Ui.Soft))
                using(var pen=new Pen(selected ? Ui.Deep : Ui.Hex(0x8ebeb3)))
                {
                    g.FillRectangle(brush,area);
                    g.DrawRectangle(pen,area);
                }
                if (area.Width<Ui.U(18) || area.Height<Ui.U(12)) continue;
                var size=area.Height<Ui.U(18) ? 11 : 12;
                if (area.Width>Ui.U(107) && name.Length>0) tag+="  "+name;
                Ui.Draw(g,tag,size,true,ink,area,TextFormatFlags.HorizontalCenter);
            }
        }
    }
}
