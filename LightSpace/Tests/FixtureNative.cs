using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace LightSpace
{
    // This GUI creates an ordinary native HWND and a standard Win32 dialog.
    // No Form, shared pixels, capture requests or communication with LightSpace.
    internal sealed class FixtureNative : NativeWindow
    {
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern bool GetUserObjectInformation(IntPtr h,int i,StringBuilder data,int length,out int used);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern IntPtr CreateWindowEx(int ex,string type,string name,int style,
            int x,int y,int width,int height,IntPtr parent,IntPtr id,IntPtr instance,IntPtr arg);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern bool SetWindowText(IntPtr handle,string value);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern int MessageBox(IntPtr owner,string text,string title,uint options);
        [DllImport("user32.dll")]
        private static extern bool InvalidateRect(IntPtr h,IntPtr rect,bool erase);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr h,int cmd);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);

        private IntPtr status,open,skip,clear,resize;
        private bool large;
        private bool changed,empty,white;
        private readonly Timer timer=new Timer {Interval=140};
        private FixtureNative()
        {
            CreateHandle(new CreateParams { Caption="原生图形测试", X=80,Y=100,Width=586,Height=388,
                Style=0x10cf0000 });
            status=Child("STATIC","等待点击",20,22,260,35,101);
            open=Child("BUTTON","打开对话框",20,90,166,44,102);
            skip=Child("BUTTON","停止绘制",20,155,166,44,103);
            clear=Child("BUTTON","纯色客户区",20,215,166,44,104);
            resize=Child("BUTTON","切换大画面",20,270,166,37,105);
            timer.Tick+=delegate
            {
                timer.Stop();
                MessageBox(Handle,"独立账户的原生提示","原生确认框",0x41);
            };
        }

        private IntPtr Child(string type,string label,int x,int y,int w,int h,int id)
        {
            IntPtr child=CreateWindowEx(0,type,label,0x50000000,x,y,w,h,Handle,new IntPtr(id),IntPtr.Zero,IntPtr.Zero);
            if (child==IntPtr.Zero) throw new InvalidOperationException();
            return child;
        }

        protected override void WndProc(ref Message m)
        {
            if (empty && (m.Msg==0x317 || m.Msg==0x318))
            {
                m.Result=new IntPtr(1);
                return;
            }
            if (m.Msg==0x14 && m.WParam!=IntPtr.Zero)
            {
                using (var g=Graphics.FromHdc(m.WParam))
                {
                    g.Clear(Color.FromArgb(249,235,209));
                    if (!white)
                    {
                        using (var b=new SolidBrush(changed ? Color.FromArgb(186,78,30) : Color.FromArgb(25,116,89)))
                            g.FillRectangle(b,305,115,72,55);
                    }
                }
                m.Result=new IntPtr(1);
                return;
            }
            if (m.Msg==0x202)
            {
                int p=m.LParam.ToInt32();
                if (new Rectangle(305,115,72,55).Contains(p&65535,p>>16))
                {
                    changed=true;
                    SetWindowText(status,"命中标记");
                    InvalidateRect(Handle,IntPtr.Zero,true);
                }
            }
            if (m.Msg==0x111)
            {
                int id=m.WParam.ToInt32() & 65535;
                if (id==102) timer.Start();
                if (id==103) empty=true;
                if (id==105)
                {
                    // Only this synthetic task window, no activation or z-order change.
                    if (SetWindowPos(Handle,IntPtr.Zero,0,0,large?586:2582,large?388:1390,0x216))
                        large=!large;
                }
                if (id==104)
                {
                    white=true;
                    foreach (var child in new[]{status,open,skip,clear,resize}) ShowWindow(child,0);
                    InvalidateRect(Handle,IntPtr.Zero,true);
                }
            }
            base.WndProc(ref m);
        }

        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                DesktopNative.SetProcessDPIAware();
                var h=DesktopNative.GetThreadDesktop(DesktopNative.GetCurrentThreadId());
                int used;
                Guid id;
                var name=new StringBuilder(128);
                string prefix="LightSpace_";
                if (args.Length!=0 || h==IntPtr.Zero || !GetUserObjectInformation(h,2,name,name.Capacity*2,out used)) return 2;
                if (name.ToString().StartsWith("LightSpace_App_",StringComparison.Ordinal)) prefix="LightSpace_App_";
                if (!name.ToString().StartsWith(prefix,StringComparison.Ordinal) ||
                    !Guid.TryParseExact(name.ToString().Substring(prefix.Length),"N",out id)) return 2;
                DesktopNative.VerifyDesktop(name.ToString());
                Application.EnableVisualStyles();
                var window=new FixtureNative();
                Application.Run();
                GC.KeepAlive(window);
                return 0;
            }
            catch { return 1; }
        }
    }
}
