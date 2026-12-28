using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Forms.Integration;
using Forms=System.Windows.Forms;
using Wpf=System.Windows.Controls;

namespace LightSpace
{
    // A standalone hybrid GUI fixture. It has no IPC with the manager
    // and runs only on the per-task non-input desktop.
    internal static class FixtureMixed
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
            new System.Windows.Application {ShutdownMode=System.Windows.ShutdownMode.OnExplicitShutdown};
            Forms.Application.EnableVisualStyles();
            using(var form=new Forms.Form {Text="混合窗口实验",StartPosition=Forms.FormStartPosition.Manual,
                Left=40,Top=40,Width=850,Height=680,AutoScaleMode=Forms.AutoScaleMode.None})
            {
                var output=new Forms.Label {Text="混合任务初始值", Left=20,Top=15,Width=750,Height=32};
                var caption=new Forms.Label {Text="原生文本",Left=20,Top=58,Width=180};
                var edit=new Forms.TextBox {Text="合成输入",Left=20,Top=85,Width=200};
                var masked=new Forms.TextBox {Text="MASKED-WIN32",PasswordChar='*',Left=20,Top=122,Width=200};
                var button=new Forms.Button {Text="汇总结果", Left=20,Top=157,Width=190};
                var check=new Forms.CheckBox {Text="纳入模拟项",Left=20,Top=195,Width=190};
                var list=new Forms.ListBox {Left=20,Top=235,Width=190,Height=70};
                list.Items.AddRange(new[]{"东校区","西校区"});
                list.SelectedIndex=0;
                var combo=new Forms.ComboBox {Left=20,Top=314,Width=190,DropDownStyle=Forms.ComboBoxStyle.DropDownList};
                combo.Items.AddRange(new[]{"上午班","下午班"});
                combo.SelectedIndex=0;
                var disabled=new Forms.Panel {Enabled=false,Left=20,Top=445,Width=190,Height=36};
                disabled.Controls.Add(new Forms.Button {Text="禁用容器按钮"});
                var hidden=new Forms.TextBox {Text="MASKED-HIDDEN",Visible=false};
                var delayed=new Forms.Button {Text="更新选项",Left=20,Top=367,Width=190};
                delayed.Click+=delegate {
                    var timer=new Forms.Timer {Interval=1600};
                    timer.Tick+=delegate {
                        timer.Stop();
                        timer.Dispose();
                        list.Items[0]="南校区";
                        output.Text="已更新选项";
                    };
                    timer.Start();
                };
                var folders=new Forms.TreeView { Left=20,Top=485,Width=210,Height=145,HideSelection=false };
                var child=folders.Nodes.Add("轮次").Nodes.Add("任务组");
                child.Nodes.Add("验收表");
                var locked=folders.Nodes.Add("未开放分组");
                locked.Nodes.Add("拒绝后不应显示");
                folders.BeforeExpand+=delegate(object sender,Forms.TreeViewCancelEventArgs e) {
                    if(e.Node==locked) { e.Cancel=true; output.Text="分组展开已拒绝"; }
                };
                var refreshTree=new Forms.Button {Text="异步更新目录",Left=20,Top=404,Width=190};
                folders.AfterSelect+=delegate {output.Text="目录选择 "+folders.SelectedNode.Text;};
                folders.AfterExpand+=delegate(object sender,Forms.TreeViewEventArgs e){output.Text="目录展开 "+e.Node.Text;};
                folders.AfterCollapse+=delegate(object sender,Forms.TreeViewEventArgs e){output.Text="目录折叠 "+e.Node.Text;};
                var host=new ElementHost {Left=260,Top=45,Width=535,Height=555};
                var panel=new Wpf.StackPanel();
                var field=new Wpf.TextBox {Text="WPF 值", Height=30};
                AutomationProperties.SetName(field,"课程名称");
                var mask=new Wpf.PasswordBox {Password="MASKED-WPF", Height=28};
                AutomationProperties.SetName(mask,"隐藏密码");
                var box=new Wpf.CheckBox {Content="审核打印",Height=32};
                var radio=new Wpf.RadioButton {Content="选择文档",Height=32};
                var wList=new Wpf.ListBox {Height=56,SelectedIndex=0};
                wList.Items.Add("计算机组成"); wList.Items.Add("计算机网络");
                var tabs=new Wpf.TabControl {Height=56};
                tabs.Items.Add(new Wpf.TabItem {Header="实验一"});
                tabs.Items.Add(new Wpf.TabItem {Header="实验二"});
                var tree=new Wpf.TreeView {Height=90};
                var node=new Wpf.TreeViewItem {Header="地点",IsExpanded=true};
                node.Items.Add(new Wpf.TreeViewItem {Header="北楼"});
                node.Items.Add(new Wpf.TreeViewItem {Header="南楼"});
                tree.Items.Add(node);
                var detail=new Wpf.Button {Content="核实名单",Height=24};
                var section=new Wpf.Expander {Header="课程详情",Content=detail,IsExpanded=false};
                detail.Click+=delegate {output.Text="已核实名单";};
                bool replaceFirst=true;
                refreshTree.Click+=delegate {
                    var timer=new Forms.Timer { Interval=1450 };
                    timer.Tick+=delegate {
                        timer.Stop();
                        timer.Dispose();
                        if (replaceFirst)
                        {
                            replaceFirst=false;
                            var oldNode=folders.Nodes[0];
                            var replacement=new Forms.TreeNode(oldNode.Text);
                            replacement.Nodes.Add("任务组").Nodes.Add("验收表");
                            // Keep both handles alive while creating the replacement.
                            folders.Nodes.Insert(1,replacement);
                            if(oldNode.IsSelected) folders.SelectedNode=replacement;
                            oldNode.Remove();
                            output.Text="同名节点已替换";
                            return;
                        }
                        folders.Nodes[0].Expand();
                        var duplicate=folders.Nodes.Add("同名分组");
                        duplicate.Nodes.Add("样本甲");
                        duplicate.Expand();
                        folders.Nodes.Add("同名分组").Nodes.Add("样本乙");
                        for(int i=0;i<16;i++) folders.Nodes.Add("补充项 "+i);
                        folders.Nodes.Add("不可见末行");
                        section.IsExpanded=true;
                        output.Text="程序已更新分组";
                    };
                    timer.Start();
                };
                var ok=new Wpf.Button {Content="提交选择",Height=32};
                var extra=new Wpf.Button {Content="禁用控件",IsEnabled=false,Height=28};
                tabs.SelectionChanged+=delegate { output.Text="实验序号 "+tabs.SelectedIndex; };
                tree.SelectedItemChanged+=delegate { output.Text="地点 "+((Wpf.TreeViewItem)tree.SelectedItem).Header; };
                wList.SelectionChanged+=delegate { output.Text="课程 "+wList.SelectedItem; };
                radio.Checked+=delegate { output.Text="文档开关"; };
                box.Checked+=delegate { output.Text="审核开关"; };
                panel.Children.Add(field); panel.Children.Add(mask); panel.Children.Add(box);
                panel.Children.Add(radio); panel.Children.Add(wList); panel.Children.Add(tabs);
                panel.Children.Add(tree); panel.Children.Add(ok); panel.Children.Add(extra); panel.Children.Add(section);
                host.Child=panel;
                form.Controls.AddRange(new Forms.Control[] {output,caption,edit,masked,button,check,list,combo,host,delayed,disabled,hidden,folders,refreshTree});
                check.CheckedChanged+=delegate { output.Text="原生勾选 "+check.Checked; };
                list.SelectedIndexChanged+=delegate { output.Text="校区 "+list.SelectedItem; };
                combo.SelectedIndexChanged+=delegate { output.Text="时段 "+combo.SelectedItem; };
                button.Click+=delegate { output.Text="原生汇总 "+edit.Text+" "+list.SelectedItem+" "+combo.SelectedItem; };
                ok.Click+=delegate {
                    var selected=tree.SelectedItem as Wpf.TreeViewItem;
                    output.Text="已选择 "+field.Text+" "+wList.SelectedItem+" "+tabs.SelectedIndex+
                        " "+(selected==null ? "未选楼" : selected.Header)+" "+box.IsChecked+" "+radio.IsChecked;
                };
                Forms.Application.Run(form);
            }
            return 0;
        }
    }
}
