using System;
using System.Drawing;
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
            protected override void WndProc(ref Message message)
            {
                // Verify the actual MK_LBUTTON message bit. WinForms
                // MouseMove can consult physical keyboard/mouse state.
                if (message.Msg==0x201) Moves=0;
                if (message.Msg==0x200 && (message.WParam.ToInt64()&1)!=0) Moves++;
                base.WndProc(ref message);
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
            using(var f=new FixtureInput()) Application.Run(f);
            return 0;
        }
    }
}