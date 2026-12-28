using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace LightSpace
{
    // Separate executable. No LightSpace IPC, no automation provider, no access to files.
    internal sealed class FixtureEditor : Form
    {
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool GetUserObjectInformation(
            IntPtr h,int index,StringBuilder name,int bytes,out int used);

        private FixtureEditor()
        {
            AutoScaleMode=AutoScaleMode.None;
            StartPosition=FormStartPosition.Manual;
            Location=new Point(60,60);
            Text="练习记录 · 外部程序";
            ClientSize=new Size(672,420);
            var title=new Label{Text="记录",Bounds=new Rectangle(25,18,80,30)};
            var notes=new TextBox {Multiline=true,Text="装配\r\n核对",Bounds=new Rectangle(25,48,400,130)};
            var secret=new TextBox {PasswordChar='*',Text="NO-EXPORT",Bounds=new Rectangle(25,208,300,30)};
            var off=new Panel {Enabled=false,Bounds=new Rectangle(345,191,300,60)};
            off.Controls.Add(new TextBox {Text="INACTIVE-EXCLUDED",Bounds=new Rectangle(5,5,270,30)});
            var list=new ListBox {Bounds=new Rectangle(448,48,200,130)};
            list.Items.AddRange(new[]{"红色","蓝色","橙色"});
            list.SelectedIndex=0;
            var status=new Label {Text="就绪",Bounds=new Rectangle(25,269,600,64)};
            list.SelectedIndexChanged+=delegate {status.Text="已选 "+list.SelectedItem;};
            var left=new Button {Text="定位",Bounds=new Rectangle(25,358,135,35)};
            var right=new Button {Text="定位",Bounds=new Rectangle(443,358,135,35)};
            left.Click+=delegate
            {
                status.Text="左侧生效";
                var shift=new Timer {Interval=1800};
                shift.Tick+=delegate {shift.Stop();shift.Dispose();right.Left-=140;status.Text="位置已更新";};
                shift.Start();
            };
            right.Click+=delegate {status.Text="右侧生效";};
            var preview=new MenuItem("预览",delegate {status.Text="结果 "+list.SelectedItem+" · "+notes.Text;},Shortcut.CtrlP);
            var disabled=new MenuItem("禁用项") {Enabled=false};
            var cancel=new MenuItem("隐藏选区",delegate {notes.Select(0,0);});
            var disable=new MenuItem("禁用预览",delegate {preview.Enabled=false;status.Text="命令已禁用";});
            var closed=new MenuItem("不可用",new[]{new MenuItem("不应列出")}) {Enabled=false};
            Menu=new MainMenu(new[]{new MenuItem("文档",new[]{preview,new MenuItem("-"),disabled,cancel,disable}),closed});
            Controls.AddRange(new Control[]{title,notes,secret,off,list,status,right,left});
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
            using(var f=new FixtureEditor()) Application.Run(f);
            return 0;
        }
    }
}
