using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace LightSpace
{
    // Ordinary WPF application. Refuse to display on any input desktop.
    internal static class FixtureWpf
    {
        [DllImport("user32.dll", CharSet=CharSet.Unicode)]
        private static extern bool GetUserObjectInformation(IntPtr handle,int index,StringBuilder value,int bytes,out int used);

        [STAThread]
        private static int Main(string[] args)
        {
            int used;
            Guid id;
            DesktopNative.SetProcessDPIAware();
            var name=new StringBuilder(128);
            var h=DesktopNative.GetThreadDesktop(DesktopNative.GetCurrentThreadId());
            if (args.Length!=0 || h==IntPtr.Zero || !GetUserObjectInformation(h,2,name,name.Capacity*2,out used)) return 2;
            string prefix=name.ToString().StartsWith("LightSpace_App_",StringComparison.Ordinal) ? "LightSpace_App_" : "LightSpace_";
            if (!name.ToString().StartsWith(prefix,StringComparison.Ordinal) ||
                !Guid.TryParseExact(name.ToString().Substring(prefix.Length),"N",out id)) return 2;
            DesktopNative.VerifyDesktop(name.ToString());
            var app=new Application();
            var panel=new StackPanel { Margin=new Thickness(30) };
            var label=new TextBlock { Text="WPF 测试任务", FontSize=22, Margin=new Thickness(0,0,0,10) };
            var value=new TextBox { Text="合成资料", FontSize=18, Height=40 };
            AutomationProperties.SetName(value,"课程名称");
            var mask=new PasswordBox { Password="MOCK-HIDDEN", Height=32 };
            AutomationProperties.SetName(mask,"合成密码");
            var check=new CheckBox { Content="包含示例", Margin=new Thickness(0,8,0,8) };
            var button=new Button { Content="写入结果", Height=42 };
            var output=new TextBlock { Text="等待测试", FontSize=16, Margin=new Thickness(0,12,0,0) };
            panel.Children.Add(label); panel.Children.Add(value); panel.Children.Add(mask); panel.Children.Add(check);
            panel.Children.Add(button); panel.Children.Add(output);
            var win=new Window { Width=520, Height=360, Left=50,Top=50, WindowStartupLocation=WindowStartupLocation.Manual,
                Content=panel, Title="独立 WPF 窗口",Background=Brushes.AliceBlue,ResizeMode=ResizeMode.NoResize };
            button.Click+=delegate { output.Text=(check.IsChecked==true ? "含示例 · " : "无示例 · ")+value.Text;win.Background=Brushes.Honeydew; };
            return app.Run(win);
        }
    }
}
