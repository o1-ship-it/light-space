using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LightSpace
{
    internal sealed class AppLibraryDialog : Sheet
    {
        private readonly TextBox alias,path;
        private readonly CheckBox draw,messages;
        private readonly ActionButton choose,remove;
        private readonly ComboBox saved;
        private readonly Label fingerprint;
        private readonly AppLibrary library;
        private ApplicationImage pending;
        internal AppLibraryDialog(string proposed=null, AppLibrary store=null) : base("应用库 · 后台启动",
            "保存名称不授予权限。每次启动都要核对程序和运行账户。文件更新后请移除旧条目再添加。","保存到应用库",678,472)
        {
            library=store ?? AppLibrary.Local;
            saved=this.Add(new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Font=Ui.Face(14),AccessibleName="已保存的程序"});
            saved.Place(24,99,W-180,31);
            remove=Ui.Button(this,"移除记录",delegate
            {
                if(saved.SelectedIndex<0) return;
                try {library.Remove((string)saved.SelectedItem); Reload(); Feedback.Text="已移除。已启动的任务请单独停止。"; }
                catch(Exception ex) { Feedback.Text=ex.Message; }
            },Tone.Danger);
            remove.Place(W-144,96,120,34);
            saved.SelectedIndexChanged+=delegate
            {
                try
                {
                    var item=library.Lookup(saved.SelectedItem as string);
                    if (item!=null) Feedback.Text=item.Program;
                }
                catch { Feedback.Text="无法读取本机记录。"; }
            };
            Ui.TextLabel(this,"新名称",14,true).Place(24,148,72,30);
            alias=Ui.Input(this);
            alias.AccessibleName="对话中的应用名称";
            alias.Place(100,148,W-124,30);
            alias.MaxLength=40;
            alias.Text=proposed??"";
            alias.TextChanged+=delegate { UpdateSave(); };
            path=Ui.Input(this,false,true);
            path.AccessibleName="核对程序路径";
            path.Place(24,191,W-180,32);
            choose=Ui.Button(this,"选择程序",async delegate
            {
                using(var dialog=new OpenFileDialog { Title="选择本机可信程序", Filter="Windows 程序 (*.exe)|*.exe",
                    RestoreDirectory=true,CheckFileExists=true,Multiselect=false,DereferenceLinks=false })
                    if(dialog.ShowDialog(this)==DialogResult.OK) await SelectImage(dialog.FileName);
            },Tone.Normal,Glyph.Folder);
            choose.Place(W-144,188,120,34);
            draw=Ui.Check(this,".NET 绘制（仅独立账户）");
            messages=Ui.Check(this,"消息兼容（任务桌面钩子权限）");
            draw.Place(24,231,218,29);
            messages.Place(244,231,W-266,29);
            draw.CheckedChanged+=delegate {UpdateSave();};
            messages.CheckedChanged+=delegate {UpdateSave();};
            fingerprint=Ui.TextLabel(this,"仅保存名称、路径、文件指纹及兼容选项。没有命令行参数。",13,false,Ui.Muted);
            fingerprint.Place(24,263,W-48,H-339);
            Apply.Enabled=false;
            AcceptButton=null;
            Reload();
            UpdateSave();
        }
        private void Reload()
        {
            try
            {
                saved.Items.Clear();
                foreach(var item in library.Entries()) saved.Items.Add(item.Name);
                remove.Enabled=saved.Enabled=saved.Items.Count>0;
                if(saved.Enabled) saved.SelectedIndex=0;
                else { saved.Items.Add("暂无自定义程序"); saved.SelectedIndex=0; }
            }
            catch {remove.Enabled=choose.Enabled=false;Feedback.Text="应用库读取失败，已停止写入。";}
        }
        internal async Task SelectImage(string program)
        {
            choose.Enabled=false;
            pending=null;
            draw.Checked=messages.Checked=false;
            UpdateSave();
            path.Text=program;
            Feedback.Text="正在检查程序…";
            try
            {
                ApplicationImage data=null;
                await Task.Run(()=>ApplicationChannel.CheckProgram(program,out data,true));
                if(IsDisposed) return;
                pending=data;
                if(alias.Text.Length==0) alias.Text=Path.GetFileNameWithoutExtension(program);
                fingerprint.Text=data.Description+(CodeDocument.IsCode(program) ?
                    "。可选 Python 双文件，仅独立账户。每次运行前须另审。" : data.Widgets!=0 ?
                    "。Qt 扩展仅用于独立账户，将改用 Qt 对话框。仅添加可信程序。" :
                    "。仅添加可信程序。同账户运行将拥有你的文件和网络权限。")+"\r\nSHA-256   "+data.Fingerprint;
                Feedback.Text="";
            }
            catch(Exception ex) {if(!IsDisposed) Feedback.Text=ex.Message;}
            finally { if(!IsDisposed) {choose.Enabled=true; UpdateSave();} }
        }
        private void UpdateSave()
        {
            bool code=pending!=null && CodeDocument.IsCode(path.Text);
            bool qt=!code && pending!=null && pending.Widgets!=0;
            draw.Text=code ? "Python 双文件（独立）" : qt ? "Qt "+pending.Widgets+" 绘制扩展（独立）" : ".NET 绘制（仅独立账户）";
            draw.Enabled=qt || pending!=null && (code || pending.Managed) && !messages.Checked;
            messages.Enabled=pending!=null && (qt || !draw.Checked);
            Apply.Enabled=pending!=null && Operation.ValidAlias(alias.Text);
        }
        protected override void Commit()
        {
            if(!Apply.Enabled || pending==null) return;
            try
            {
                bool project=draw.Checked && CodeDocument.IsCode(path.Text);
                library.Add(new AppEntry(alias.Text,path.Text,pending.Fingerprint,draw.Checked && !project && pending.Managed,
                    messages.Checked,draw.Checked && !project ? pending.Widgets : 0,project));
                base.Commit();
            }
            catch(Exception ex) {Feedback.Text=ex.Message;}
        }
    }
}
