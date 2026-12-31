using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal sealed class CommandDialog : Sheet
    {
        private readonly Map[] items;
        private readonly ListBox list;
        internal string Id;

        internal CommandDialog(Map[] commands):base("菜单命令",
            "只显示当前窗口已启用的标准菜单或 Qt 菜单。调用可能更改文件或提交数据。自绘菜单或尚未生成的菜单可能不会列出。",
            "执行一次",696,456)
        {
            AcceptButton=null;
            items=commands;
            list=this.Add(new ListBox {IntegralHeight=false, BorderStyle=BorderStyle.FixedSingle,Font=Ui.Face(15),
                HorizontalScrollbar=true,AccessibleName="可用菜单命令"});
            list.Place(24,100,W-48,H-181);
            foreach(var item in commands)
                list.Items.Add((Equals(item["checked"],true) ? "  ✓  " : "      ")+(string)item["label"]);
            Apply.Enabled=false;
            list.SelectedIndexChanged+=delegate { Apply.Enabled=list.SelectedIndex>=0; };
            Feedback.ForeColor=Ui.Muted;
            Feedback.Text=commands.Length==0 ? "没有可用的菜单命令。可尝试「操作控件」。" :
                "核对路径后执行。发送后请检查结果或新窗口。";
        }

        protected override void Commit()
        {
            if (list.SelectedIndex<0) return;
            Id=(string)items[list.SelectedIndex]["command_id"];
            DialogResult=DialogResult.OK;
        }
    }

    internal sealed class KeyDialog : Sheet
    {
        private readonly Map[] items;
        private readonly ComboBox targets, actions;
        private readonly Label detail, label;
        private readonly TextBox input;
        private string[] keys=new string[0];
        internal string Target, Command, Value;

        internal KeyDialog(Map[] available) : base("后台按键",
            "限定在所选目标内，不使用系统键盘或剪贴板。插入文字会替换当前选区。请勿填写密码或令牌。",
            "执行一次",630,465)
        {
            items=available;
            AcceptButton=null;
            int left=24,right=W-48;
            Ui.TextLabel(this,"操作目标",14,true).Place(left,96,86,27);
            targets=Ui.Combo(this);
            targets.AccessibleName="按键目标";
            targets.Place(left+92,96,right-92,29);
            targets.DropDownWidth=Ui.U(right);
            for(int i=0;i<items.Length;i++)
            {
                var item=items[i];
                string kind=Equals(item["role"],"text") ? "文字" : "导航";
                targets.Items.Add((i+1)+"   "+kind+"    ·    "+item["name"]+"    ("+item["x"]+", "+item["y"]+")");
            }
            detail=Ui.TextLabel(this,"",14,false,Ui.Deep);
            detail.UseMnemonic=false;
            detail.Place(left,130,right,54);
            Ui.TextLabel(this,"按键动作",14,true).Place(left,196,86,27);
            actions=Ui.Combo(this);
            actions.AccessibleName="可用按键";
            actions.Place(left+92,196,right-92,29);
            label=Ui.TextLabel(this,"",13,false,Ui.Muted);
            label.Place(left,235,right,27);
            input=Ui.Input(this,true);
            input.AccessibleName="插入到选区的文字";
            input.MaxLength=LiveCommon.MaxValue;
            input.Place(left,266,right,H-345);
            targets.SelectedIndexChanged+=delegate { ChooseTarget(); };
            actions.SelectedIndexChanged+=delegate { ChooseAction(); };
            input.TextChanged+=delegate { UpdateReady(); };
            Feedback.ForeColor=Ui.Muted;
            if (items.Length!=0) targets.SelectedIndex=0;
            else
            {
                targets.Enabled=actions.Enabled=input.Enabled=Apply.Enabled=false;
                detail.Text="这里没有可用的按键目标。可改用「操作控件」，或切换到其他窗口。";
                Feedback.Text="本次未发送任何按键。";
            }
        }

        private static string Describe(string key)
        {
            switch(key)
            {
                case "insert_text": return "插入或替换选区";
                case "left": return "←    左";
                case "right": return "→    右";
                case "up": return "↑    上";
                case "down": return "↓    下";
                case "ctrl+a": return "Ctrl + A    全选";
                case "ctrl+home": return "Ctrl + Home    跳到开头";
                case "ctrl+end": return "Ctrl + End    跳到末尾";
                case "shift+left": return "Shift + ←    向左扩选";
                case "shift+right": return "Shift + →    向右扩选";
                case "ctrl+left": return "Ctrl + ←    到上一词";
                case "ctrl+right": return "Ctrl + →    到下一词";
                case "ctrl+shift+left": return "Ctrl + Shift + ←    向左选词";
                case "ctrl+shift+right": return "Ctrl + Shift + →    向右选词";
                case "ctrl+shift+home": return "Ctrl + Shift + Home    选至开头";
                case "ctrl+shift+end": return "Ctrl + Shift + End    选至末尾";
                case "ctrl+backspace": return "Ctrl + Backspace    向前删词";
                case "ctrl+delete": return "Ctrl + Delete    向后删词";
                case "shift+home": return "Shift + Home    选至行首";
                case "shift+end": return "Shift + End    选至行尾";
                case "enter": return "Enter    回车";
                case "space": return "Space    空格";
                case "delete": return "Delete    向后删除";
                case "backspace": return "Backspace    退格";
                case "home": return "Home    移到开头";
                case "end": return "End    移到末尾";
                case "page_up": return "Page Up    上一页";
                case "page_down": return "Page Down    下一页";
                case "escape": return "Esc    退出当前操作";
                default: return key;
            }
        }

        private void ChooseTarget()
        {
            if (targets.SelectedIndex<0) return;
            input.Clear();
            var item=items[targets.SelectedIndex];
            int a=(int)item["selection_start"],b=(int)item["selection_end"];
            bool edit=Equals(item["role"],"text");
            detail.Set(edit ? (a==b ? (a==0 ? "光标在开头" : a==(int)item["length"] ? "光标在末尾" : "光标位置 "+a) :
                a==0 && b==(int)item["length"] ? "当前已全选" : "当前选区 "+a+" – "+b)+"    ·    原文预览\r\n"+LiveCommon.Clip(((string)item["preview"]).Replace("\r"," ").Replace("\n"," "),60) :
                "导航键由目标程序处理，可能触发真实操作。请在执行后核对画面或控件。");
            actions.Items.Clear();
            keys=((object[])item["keys"]).Cast<string>().OrderBy(k=>k=="insert_text" ? 0 : k=="ctrl+a" ? 1 : 2).ToArray();
            actions.Items.AddRange(keys.Select(Describe).Cast<object>().ToArray());
            actions.SelectedIndex=0;
            ChooseAction();
        }

        private void ChooseAction()
        {
            bool edit=actions.SelectedIndex>=0 && keys[actions.SelectedIndex]=="insert_text";
            label.Set(edit ? "要插入的文字" : "仅执行所选按键，无需填写文字。");
            input.Enabled=edit;
            input.BackColor=edit ? Color.White : Ui.Paper;
            Feedback.Set(edit ? "核对目标和选区后再执行。" : "每次只发送一次操作。");
            UpdateReady();
        }

        private void UpdateReady()
        {
            Apply.Enabled=targets.SelectedIndex>=0 && actions.SelectedIndex>=0 &&
                (keys[actions.SelectedIndex]!="insert_text" || input.Text.Length>0);
        }

        protected override void Commit()
        {
            if (!Apply.Enabled || targets.SelectedIndex<0 || actions.SelectedIndex<0) return;
            Target=(string)items[targets.SelectedIndex]["target_id"];
            Command=keys[actions.SelectedIndex];
            Value=Command=="insert_text" ? input.Text : "";
            if (!Operation.ValidAppKey(Command,Value)) { Feedback.Set("内容包含不支持的字符。"); return; }
            DialogResult=DialogResult.OK;
        }
    }

    internal sealed class OverviewDialog : Sheet
    {
        private readonly AppOverview overview;
        private readonly Canvas picture;
        private readonly ComboBox windows;
        internal string LayoutMode, Selection;
        internal int Offset;

        internal OverviewDialog(AppOverview data) : base("窗口总览",
            "全景按位置合成本次任务最多 32 个窗口，可能缺图。单击仅选择观察目标，被遮挡的窗口可按编号选择。",
            "切换窗口",960,708)
        {
            overview=data;
            AcceptButton=null;
            LayoutMode=data.Layout;
            Offset=data.Offset;
            bool tiles=LayoutMode=="tiles";
            bool desktop=LayoutMode=="desktop";
            Heading.Place(24,15,W-448,34);
            Ui.Button(this,"平铺",delegate { Reload("tiles",Offset); },tiles ? Tone.Tint : Tone.Normal)
                .Place(W-401,16,80,34);
            Ui.Button(this,"层叠",delegate { Reload("stack",Offset); },LayoutMode=="stack" ? Tone.Tint : Tone.Normal)
                .Place(W-312,16,80,34);
            Ui.Button(this,"任务全景",delegate { Reload("desktop",0); },desktop ? Tone.Tint : Tone.Normal)
                .Place(W-223,16,96,34);
            Ui.Button(this,"刷新",delegate { Reload(LayoutMode,Offset); },Tone.Normal,Glyph.Refresh)
                .Place(W-118,16,94,34);
            picture=this.Add(new Canvas());
            picture.UpdateImage(data.Picture.Png,"");
            picture.AccessibleName="应用窗口快照";
            picture.Place(24,97,W-48,H-223);
            picture.MouseClick+=delegate(object sender,MouseEventArgs e) { if (e.Button==MouseButtons.Left) Pick(e.Location); };
            windows=Ui.Combo(this);
            windows.AccessibleName="总览目标窗口";
            int current=-1;
            for (int i=0;i<data.Windows.Length;i++)
            {
                var item=data.Windows[i];
                bool selected=Equals(item["selected"],true);
                if (selected) current=i;
                string name=new string(((string)item["title"]).Where(c=>!Char.IsControl(c) &&
                    Char.GetUnicodeCategory(c)!=System.Globalization.UnicodeCategory.Format).ToArray()).Trim();
                windows.Items.Add("#"+((int)item["number"]).ToString("D2")+"    "+
                    (Equals(item["primary_process"],true) ? "主进程" : "子进程")+
                    (selected ? "    当前" : "")+(Equals(data.Regions[i]["captured"],true) ? "" : "    未取到画面")+
                    "    "+(name.Length==0 ? "无标题" : name));
            }
            windows.Place(24,H-112,W-238,30);
            windows.DropDownWidth=Ui.U(W-48);
            windows.SelectedIndex=current;
            windows.SelectedIndexChanged+=delegate { Apply.Enabled=windows.SelectedIndex>=0; };
            Apply.Enabled=current>=0;
            var prev=Ui.Button(this,"上一组",delegate { Reload(LayoutMode,Math.Max(0,Offset-6)); });
            prev.Place(W-204,H-115,86,34);
            prev.Enabled=!desktop && Offset>0;
            var next=Ui.Button(this,"下一组",delegate { Reload(LayoutMode,Offset+6); });
            next.Place(W-110,H-115,86,34);
            next.Enabled=!desktop && Offset+6<data.Total;
            int missing=data.Regions.Count(m=>!Equals(m["captured"],true));
            Feedback.ForeColor=missing>0 ? Ui.Amber : Ui.Deep;
            Feedback.Text="第 "+(Offset+1)+"–"+(Offset+data.Windows.Length)+" 项    /    共 "+data.Total+" 个窗口"+
                (missing==0 ? "" : "    ·    "+missing+" 个缺图");
        }

        internal void Pick(Point p)
        {
            var box=picture.ImageBounds();
            if (!box.Contains(p)) return;
            int x=(int)((p.X-box.Left)*(double)overview.Picture.Width/box.Width);
            int y=(int)((p.Y-box.Top)*(double)overview.Picture.Height/box.Height);
            for(int i=0;i<overview.Regions.Length;i++)
            {
                var r=overview.Regions[i];
                var bounds=new Rectangle((int)r["x"],(int)r["y"],(int)r["width"],(int)r["height"]);
                if(bounds.Contains(x,y)) { windows.SelectedIndex=i; return; }
            }
        }

        private void Reload(string mode,int offset)
        {
            LayoutMode=mode;
            Offset=offset;
            DialogResult=DialogResult.Retry;
        }

        protected override void Commit()
        {
            if(windows.SelectedIndex<0) return;
            Selection=(string)overview.Windows[windows.SelectedIndex]["window_id"];
            DialogResult=DialogResult.OK;
        }
    }
}
