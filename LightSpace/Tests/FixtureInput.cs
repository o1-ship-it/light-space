using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace LightSpace
{
    // No external access. Only permits a fresh non-input task desktop.
    internal sealed class FixtureInput : Form
    {
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool GetUserObjectInformation(
            IntPtr h,int index,StringBuilder name,int bytes,out int used);

        private sealed class SourcePanel : Panel
        {
            internal int Moves;
            internal bool CountOnly;
            private int downs,ups,lastX,lastY;

            internal void ResetMessages() { downs=Moves=ups=lastX=lastY=0; }
            internal string Messages()
            {
                return downs+" "+Moves+" "+ups+" "+lastX+" "+lastY;
            }

            protected override void WndProc(ref Message message)
            {
                // Verify the actual MK_LBUTTON message bit. WinForms
                // MouseMove can consult physical keyboard/mouse state.
                bool down=message.Msg==0x201,up=message.Msg==0x202;
                bool move=message.Msg==0x200 && (message.WParam.ToInt64()&1)!=0;
                if (CountOnly && (down || move || up))
                {
                    if (down) downs++;
                    if (move) Moves++;
                    if (up)
                    {
                        ups++;
                        long position=message.LParam.ToInt64();
                        lastX=unchecked((short)position);
                        lastY=unchecked((short)(position>>16));
                    }
                    // Observe actual dispatch without letting the synthetic
                    // panel take WinForms mouse capture or change focus.
                    message.Result=IntPtr.Zero;
                    return;
                }
                if (down) Moves=0;
                if (move) Moves++;
                base.WndProc(ref message);
            }
        }

        // Only the isolated guard case sets the marker in its own disposable
        // fixture folder. Count received messages, not just final values.
        private sealed class GuardEdit : TextBox
        {
            internal int Writes,MaskedReads;
            internal Action Written;
            internal bool MaskAfter;
            private bool masked;

            [DllImport("user32.dll")] private static extern bool InSendMessage();

            internal void Mask(bool value)
            {
                PasswordChar=value ? '*' : '\0';
                masked=value;
            }

            protected override void WndProc(ref Message message)
            {
                bool write=(message.Msg==12 || message.Msg==0xc2) && InSendMessage();
                if (write) { Writes++; if (Written!=null) Written(); }
                if (masked && message.Msg==13 && InSendMessage()) MaskedReads++;
                base.WndProc(ref message);
                if (write && MaskAfter) Mask(true);
            }
        }

        private sealed class GuardCard : Form
        {
            protected override bool ShowWithoutActivation { get { return true; } }
        }

        // Mutate actual HMENUs on the owning UI thread. WinForms setters can
        // rebuild a menu and accidentally test only handle replacement.
        private sealed class GuardMenuForm : Form
        {
            [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
            private struct Entry
            {
                internal uint Size, Mask, Type, State, Id;
                internal IntPtr Sub, Checked, Unchecked, Data;
                internal string Text;
                internal uint Length;
                internal IntPtr Bitmap;
            }

            [DllImport("user32.dll")] private static extern IntPtr GetMenu(IntPtr h);
            [DllImport("user32.dll")] private static extern IntPtr GetSubMenu(IntPtr menu,int position);
            [DllImport("user32.dll")] private static extern uint GetMenuItemID(IntPtr menu,int position);
            [DllImport("user32.dll",CharSet=CharSet.Unicode)]
            private static extern bool SetMenuItemInfo(IntPtr menu,uint position,bool byPosition,[In] ref Entry entry);

            private IntPtr root, popup;
            private uint first, second;
            private int receivedA, receivedB;
            private bool renamed;

            protected override void WndProc(ref Message message)
            {
                // Count actual menu messages even when a disabled parent or
                // WinForms would suppress the corresponding Click handler.
                if (root!=IntPtr.Zero && message.Msg==0x111 && message.LParam==IntPtr.Zero)
                {
                    if (message.WParam.ToInt64()==first && !renamed) receivedA++;
                    else receivedB++;
                }
                base.WndProc(ref message);
            }

            private static bool Set(IntPtr menu,uint position,string text,uint? state=null)
            {
                var entry=new Entry {Size=(uint)Marshal.SizeOf(typeof(Entry)),Text=text,
                    Length=text==null ? 0u : (uint)text.Length,Mask=(text==null ? 0u : 0x40u) |
                    (state.HasValue ? 1u : 0u),State=state.GetValueOrDefault()};
                return SetMenuItemInfo(menu,position,true,ref entry);
            }

            private bool Attached()
            {
                return root!=IntPtr.Zero && popup!=IntPtr.Zero && GetMenu(Handle)==root &&
                    GetSubMenu(root,0)==popup && first!=second && first>0 && first<0xf000 && second>0 &&
                    second<0xf000 && GetMenuItemID(popup,0)==first && GetMenuItemID(popup,1)==second;
            }

            internal string ChangeMenu(string action)
            {
                const string save="&Save A\tCtrl+S";
                if (action=="menuStart")
                {
                    root=GetMenu(Handle);
                    popup=GetSubMenu(root,0);
                    first=GetMenuItemID(popup,0);
                    second=GetMenuItemID(popup,1);
                    receivedA=receivedB=0;
                }
                if (!Attached()) return "recreated";
                bool ok;
                switch (action)
                {
                    case "menuStart": case "menuRestore":
                        renamed=false;
                        ok=Set(root,0,"Record",0) && Set(popup,0,save) && Set(popup,1,"Other",0);
                        break;
                    case "menuText": renamed=true; ok=Set(popup,0,"&Save B\tCtrl+S"); break;
                    case "menuRaw": ok=Set(popup,0,save+" "); break;
                    case "menuParent": ok=Set(root,0,null,3); break;
                    case "menuPath": ok=Set(root,0,"Other record"); break;
                    case "menuMnemonic": ok=Set(popup,1,"Sa&ve A\tCtrl+S"); break;
                    case "menuShortcut": ok=Set(popup,1,"&Save A\tCtrl+T"); break;
                    case "menuSuffix": ok=Set(popup,1,"Save A(&A)\tCtrl+S"); break;
                    case "menuLiteral": ok=Set(popup,1,"&&Save A\tCtrl+S"); break;
                    case "menuState": return receivedA+" "+receivedB;
                    default: return "unknown";
                }
                return ok && Attached() ? "ok" : "recreated";
            }
        }

        private static void GuardWindow(string home)
        {
            using (var main=new GuardMenuForm {Text="Guard main",ClientSize=new Size(490,320),
                AutoScaleMode=AutoScaleMode.None,StartPosition=FormStartPosition.Manual,Location=new Point(45,50)})
            using (var other=new GuardCard {Text="Card A",ClientSize=new Size(215,150),
                AutoScaleMode=AutoScaleMode.None,StartPosition=FormStartPosition.Manual,Location=new Point(590,50)})
            using (var timer=new Timer {Interval=20})
            {
                var edit=new GuardEdit {Text="stable",Bounds=new Rectangle(20,40,320,30)};
                var button=new Button {Text="Guard action",Bounds=new Rectangle(20,100,170,40)};
                var content=new Label {Text="Part A",Bounds=new Rectangle(10,10,180,40)};
                var marker=new Panel {Bounds=new Rectangle(20,65,150,55),BackColor=Color.FromArgb(16,92,127)};
                int clicks=0,active=0;
                var records=new[]{"stable","stable"};
                var writes=new int[2];
                var saves=new int[2];
                edit.Written=delegate { writes[active]++; };
                EventHandler save=delegate { clicks++; saves[active]++; records[active]=edit.Text; };
                button.Click+=save;
                main.Menu=new MainMenu(new[]{new MenuItem("Record",new[]{new MenuItem("Save",save),
                    new MenuItem("Other",delegate { saves[1]++; }) {Enabled=false}})});
                main.Controls.AddRange(new Control[]{edit,button});
                other.Controls.AddRange(new Control[]{content,marker});
                main.Shown+=delegate { other.Show(); timer.Start(); };
                timer.Tick+=delegate
                {
                    foreach (string action in new[]{"reset","mask","lock","change","caption","after",
                        "short","longA","longB","docA","docB","suffixA","suffixB","records","status",
                        "menuStart","menuRestore","menuText","menuRaw","menuParent","menuPath",
                        "menuMnemonic","menuShortcut","menuSuffix","menuLiteral","menuState"})
                    {
                        string signal=Path.Combine(home,action+".request");
                        if (!File.Exists(signal)) continue;
                        try { File.Delete(signal); }
                        catch (IOException) { continue; }
                        IntPtr a=edit.Handle,b=button.Handle,c=other.Handle,d=main.Handle;
                        switch (action)
                        {
                            case "reset":
                                active=0; main.Text="Guard main"; records[0]=records[1]="stable";
                                writes[0]=writes[1]=saves[0]=saves[1]=0;
                                edit.MaskAfter=false; edit.Mask(false); edit.ReadOnly=false;
                                edit.Text="stable"; button.Text="Guard action"; clicks=0;
                                edit.MaskedReads=edit.Writes=0;
                                break;
                            case "mask": edit.Mask(true); break;
                            case "lock": edit.ReadOnly=true; break;
                            case "change": edit.Text="changed"; break;
                            case "caption": button.Text="Changed action"; break;
                            case "after": edit.MaskAfter=true; break;
                            case "short": other.Text="Card B"; content.Text="Part B"; break;
                            case "longA": other.Text=new string('x',160)+"A"; content.Text="Part A";
                                marker.BackColor=Color.FromArgb(16,92,127); break;
                            case "longB": other.Text=new string('x',160)+"B"; content.Text="Part B";
                                marker.BackColor=Color.FromArgb(179,116,29); break;
                            case "docA": case "docB": case "suffixA": case "suffixB":
                                records[active]=edit.Text;
                                active=action.EndsWith("A",StringComparison.Ordinal) ? 0 : 1;
                                main.Text=(action.StartsWith("doc",StringComparison.Ordinal) ? "Record " : new string('x',160))+
                                    (active==0 ? "A" : "B");
                                if (edit.Text!=records[active]) edit.Text=records[active];
                                break;
                        }
                        string state=action.StartsWith("menu",StringComparison.Ordinal) ? main.ChangeMenu(action) : "ok";
                        if (action=="status")
                        {
                            string value=edit.Text;
                            state=edit.Writes+" "+edit.MaskedReads+" "+clicks+" "+
                                (value=="stable" ? "initial" : value=="changed" ? "changed" :
                                value=="verified" ? "written" : "other");
                        }
                        if (action=="records")
                        {
                            records[active]=edit.Text;
                            state=active+" "+writes[0]+" "+writes[1]+" "+saves[0]+" "+saves[1]+" "+
                                (records[0]=="stable" ? "initial" : records[0]=="verified" ? "written" : "other")+" "+
                                (records[1]=="stable" ? "initial" : "changed");
                        }
                        if (a!=edit.Handle || b!=button.Handle || c!=other.Handle || d!=main.Handle) state="recreated";
                        string temp=Path.Combine(home,"guard.tmp");
                        File.WriteAllText(temp,state);
                        File.Move(temp,Path.Combine(home,action+".ack"));
                    }
                };
                Application.Run(main);
            }
        }

        // The callback waits for the UI thread to complete each mutation.
        // Each twin has a distinct HWND and counters but the same painted pixels.
        private static void CrossWindow(string home)
        {
            using (var main=new Form {Text="Cross guard",ClientSize=new Size(600,390),
                AutoScaleMode=AutoScaleMode.None,StartPosition=FormStartPosition.Manual,Location=new Point(40,40)})
            using (var timer=new Timer {Interval=15})
            {
                var source=new SourcePanel {CountOnly=true,Bounds=new Rectangle(20,125,270,140),BackColor=Color.FromArgb(16,92,127)};
                var dest=new SourcePanel {CountOnly=true,Bounds=new Rectangle(290,125,270,140),BackColor=Color.FromArgb(179,116,29)};
                var sourceTwin=new SourcePanel {CountOnly=true,Bounds=source.Bounds,BackColor=source.BackColor};
                var destTwin=new SourcePanel {CountOnly=true,Bounds=dest.Bounds,BackColor=dest.BackColor};
                var cover=new SourcePanel {CountOnly=true,Visible=false,Bounds=new Rectangle(330,145,1,30)};
                var mask=new TextBox {TabStop=false,Visible=false,BorderStyle=BorderStyle.None,AutoSize=false,
                    PasswordChar='*',Text="guard",Bounds=new Rectangle(233,145,1,30)};
                main.Controls.AddRange(new Control[]{mask,cover,source,dest,sourceTwin,destTwin});
                main.Shown+=delegate { timer.Start(); };
                timer.Tick+=delegate
                {
                    foreach (string action in new[]{"reset","mask","tail","slope","cover","src","dst","title","twins","status"})
                    {
                        string file=Path.Combine(home,"cross-"+action);
                        if (!File.Exists(file+".request")) continue;
                        try { File.Delete(file+".request"); }
                        catch (IOException) { continue; }
                        IntPtr a=source.Handle,b=dest.Handle,c=sourceTwin.Handle,d=destTwin.Handle;
                        string state="ok";
                        if (action=="reset")
                        {
                            cover.Hide(); mask.Hide();
                            main.Text=new string('x',160)+"A";
                            source.BringToFront(); dest.BringToFront();
                            source.ResetMessages(); dest.ResetMessages(); cover.ResetMessages();
                            sourceTwin.ResetMessages(); destTwin.ResetMessages();
                            if (main.GetChildAtPoint(new Point(80,160))!=source ||
                                main.GetChildAtPoint(new Point(480,160))!=dest) state="missing front panel";
                        }
                        else if (action=="status")
                            state=source.Messages()+" / "+dest.Messages()+" / "+cover.Messages();
                        else if (action=="twins") state=sourceTwin.Messages()+" / "+destTwin.Messages();
                        else if (action=="title") main.Text=new string('x',160)+"B";
                        else if (action=="src" || action=="dst")
                        {
                            var twin=action=="src" ? sourceTwin : destTwin;
                            twin.BringToFront();
                            if (main.GetChildAtPoint(new Point(action=="src" ? 80 : 480,160))!=twin)
                                state="missing twin";
                        }
                        else
                        {
                            bool slope=action=="slope";
                            int x=action=="mask" ? 233 : action=="tail" ? 473 : slope ? 260 : 330;
                            Control blocker=action=="cover" ? (Control)cover : mask;
                            var rect=new Rectangle(x,slope ? 133 : 145,1,30);
                            blocker.Bounds=rect;
                            blocker.Show();
                            blocker.BringToFront();
                            if (!blocker.IsHandleCreated || !blocker.Visible || blocker.Bounds!=rect ||
                                main.GetChildAtPoint(new Point(x,slope ? 162 : 160))!=blocker)
                                state="missing blocker";
                        }
                        if (a!=source.Handle || b!=dest.Handle || c!=sourceTwin.Handle || d!=destTwin.Handle)
                            state="recreated";
                        File.WriteAllText(file+".tmp",state);
                        File.Move(file+".tmp",file+".ack");
                    }
                };
                Application.Run(main);
            }
        }

        private FixtureInput()
        {
            AutoScaleMode=AutoScaleMode.None;
            StartPosition=FormStartPosition.Manual;
            Location=new Point(40,40);
            Text="编辑任务";
            ClientSize=new Size(600,390);
            var notes=new TextBox {Multiline=true,Text="alpha one\r\n杭州 🌙",Bounds=new Rectangle(20,25,450,80)};
            var status=new Label {Text="未拖动",Bounds=new Rectangle(20,290,550,40)};
            var source=new SourcePanel {Bounds=new Rectangle(20,125,270,140),BackColor=Color.FromArgb(16,92,127)};
            var destination=new Panel {Bounds=new Rectangle(290,125,270,140),BackColor=Color.FromArgb(179,116,29)};
            var mask=new TextBox {PasswordChar='*',Text="hidden",Bounds=new Rectangle(233,213,8,27)};
            // Entire password field fits between two move samples.
            var detached=new Button {Text="展开卡片",Bounds=new Rectangle(20,332,140,35)};
            detached.Click+=delegate {
                status.Text="正在展开";
                for (int i=0;i<7;i++)
                {
                    var child=new Form {Text="并排图 "+(i+1),ClientSize=new Size(174,100),
                        AutoScaleMode=AutoScaleMode.None,StartPosition=FormStartPosition.Manual,
                        Location=new Point(660+(i%2)*190,42+(i/2)*160),BackColor=Color.White};
                    child.Controls.Add(new Panel {Bounds=new Rectangle(32,23,88,54),BackColor=Color.FromArgb(32+i*10,92,127)});
                    child.Controls.Add(new Label {Text="卡片 "+(i+1),Bounds=new Rectangle(8,4,150,18),ForeColor=Color.Black});
                    try { child.Show(); }
                    catch(Exception e) { status.Text=e.GetType().Name+" "+e.Message; return; }
                    status.Text="已展开 "+(i+1);
                }
            };
            source.MouseDown+=delegate {status.Text="按下";};
            source.MouseUp+=delegate(object sender,MouseEventArgs e)
            {
                bool inside=destination.Bounds.Contains(e.X+source.Left,e.Y+source.Top);
                status.Text=(inside ? "抵达" : "中止")+" "+source.Moves+" "+e.X+" "+e.Y;
                if (inside) destination.BackColor=Color.FromArgb(12,134,86);
            };
            var empty=new Button {Text="空白覆盖",Bounds=new Rectangle(210,332,140,35)};
            empty.Click+=delegate
            {
                var child=new Form {Text="空白",AutoScaleMode=AutoScaleMode.None,ClientSize=new Size(174,100),
                    StartPosition=FormStartPosition.Manual,Location=new Point(660,42),BackColor=Color.White};
                child.Show();
            };
            var save=new MenuItem("保存样本",delegate {status.Text="已保存 "+notes.Text;},Shortcut.CtrlS);
            var disabled=new MenuItem("不显示",delegate {},Shortcut.CtrlO) {Enabled=false};
            var file=new MenuItem("文件",new[]{save,disabled});
            Menu=new MainMenu(new[]{file});
            Controls.AddRange(new Control[]{notes,status,mask,source,destination,detached,empty});
            mask.BringToFront();
        }

        [STAThread]
        private static int Main()
        {
            DesktopNative.SetProcessDPIAware();
            var desk=DesktopNative.GetThreadDesktop(DesktopNative.GetCurrentThreadId());
            var name=new StringBuilder(128);
            int used;
            if (desk==IntPtr.Zero || !GetUserObjectInformation(desk,2,name,name.Capacity*2,out used)) return 2;
            string id=name.ToString();
            string prefix=id.StartsWith("LightSpace_App_",StringComparison.Ordinal) ? "LightSpace_App_" : "LightSpace_";
            Guid token;
            if (!id.StartsWith(prefix,StringComparison.Ordinal) || !Guid.TryParseExact(id.Substring(prefix.Length),"N",out token)) return 2;
            DesktopNative.VerifyDesktop(id);
            Application.EnableVisualStyles();
            // In managed drawing mode the host's base directory is different
            // from the copied fixture whose private work folder holds the flag.
            string data=Path.Combine(Path.GetDirectoryName(typeof(FixtureInput).Assembly.Location),"work");
            if (File.Exists(Path.Combine(data,"cross-guards.flag"))) CrossWindow(data);
            else if (File.Exists(Path.Combine(data,"native-guards.flag"))) GuardWindow(data);
            else using(var f=new FixtureInput()) Application.Run(f);
            return 0;
        }
    }
}
