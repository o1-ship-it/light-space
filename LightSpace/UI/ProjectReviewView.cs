using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LightSpace
{
    // Opened only by a local click. No focus changes or modal prompts on submission.
    internal sealed class ProjectReviewView : Panel
    {
        private readonly ManagerForm host;
        private readonly Label title, inputTitle, notice;
        private readonly TextBox code, input;
        private readonly CheckBox verified;
        private readonly ActionButton approve, reject, cancel, back, save;
        private readonly Font mono;
        private Workspace task;
        private LabProgram displayed;
        private Workspace.ReviewedRun latest;
        private bool working;
        private bool ready;

        internal ProjectReviewView(ManagerForm manager)
        {
            host = manager;
            BackColor = Color.White;
            mono = new Font("Consolas", Ui.U(15), FontStyle.Regular, GraphicsUnit.Pixel);
            title = Ui.TextLabel(this, "", 15, true);
            inputTitle = Ui.TextLabel(this, "input.txt", 14, true);
            code = Field("待审 main.py 或运行结果");
            input = Field("待审 input.txt");
            notice = Ui.TextLabel(this, "", 13, false, Ui.Amber);
            verified = Ui.Check(this, "我已核对代码和输入");
            verified.CheckedChanged += delegate { approve.Enabled = ready && verified.Checked; };
            approve = Ui.Button(this, "批准一次", delegate { Start(); }, Tone.Accent, Glyph.Play);
            reject = Ui.Button(this, "拒绝", delegate { Reject(); }, Tone.Normal);
            cancel = Ui.Button(this, "取消运行", delegate { host.Controller.CancelProgram(task); }, Tone.Danger);
            save = Ui.Button(this, "另存运行记录", delegate {
                var state=host.Controller.State();
                if (task==null || latest==null || state.Space!=task || state.Stopping || !task.Valid ||
                    latest!=task.LastProject || task.Programs.Pending!=null || host.Controller.RunningProgram(task)) return;
                host.SaveText("轻境-Python-"+latest.Program.Id.Substring(0,8),latest.Text());
            }, Tone.Normal);
            back = Ui.Button(this, "返回画面", delegate { verified.Checked=false; Visible=false; });
            Resize += delegate { Arrange(); };
            Visible = false;
        }

        private TextBox Field(string name)
        {
            var field = Ui.Input(this,true,true);
            field.AccessibleName = name;
            field.Font = mono;
            field.WordWrap = false;
            field.ScrollBars = ScrollBars.Both;
            return field;
        }

        private void Arrange()
        {
            int w=Ui.L(Width), h=Ui.L(Height), bottom=h-38;
            int split = displayed == null ? w : 2*w/3;
            title.Place(0,0,Math.Min(w-115,split),34);
            back.Place(w-104,0,104,34);
            inputTitle.Place(split+10,0,Math.Max(1,w-118-split),34);
            code.Place(0,42,split,bottom-88);
            input.Place(split+10,42,Math.Max(1,w-split-10),bottom-88);
            notice.Place(0,bottom-44,w,40);
            verified.Place(0,bottom,w-218,36);
            reject.Place(w-204,bottom,84,36);
            approve.Place(w-112,bottom,112,36);
            cancel.Place(w-112,bottom,112,36);
            save.Place(w-152,bottom,152,36);
        }

        internal void Bind(Workspace value)
        {
            task = value;
            Visible = working = ready = verified.Checked = false;
            displayed = null;
            latest = null;
            ShowText(code,"");
            ShowText(input,"");
        }

        private static void ShowText(TextBox field,string value)
        {
            field.Text = value.Replace("\r\n","\n").Replace("\n","\r\n");
            field.ClearUndo();
            field.SelectionStart = field.SelectionLength = 0;
        }

        internal void Open()
        {
            if (task == null || host.Controller.State().Space != task) return;
            Sync(host.Controller.State());
            BringToFront();
            Visible = true;
            Arrange();
        }

        internal void Sync(Snapshot snapshot)
        {
            if (task == null || snapshot.Space != task) return;
            bool executing = host.Controller.RunningProgram(task);
            var item = task.Programs.Pending;
            var result = executing || item!=null ? null : task.LastProject;
            if (item != displayed || result != latest)
            {
                verified.Checked = false;
                displayed = item;
                latest = result;
                ShowText(code,item != null ? item.Code : result != null ? result.Text() : "");
                ShowText(input,item == null ? "" : item.Stdin);
                Arrange();
            }
            bool pending = item != null;
            title.Set(pending ? "main.py    ·    "+item.Id.Substring(0,8)+"    ·    "+item.Code.Length+" 字符" :
                executing ? "正在独立账户中运行…" : result != null ? result.Program.Id.Substring(0,8)+" · "+result.Result.Summary : "没有待审程序");
            inputTitle.Set("input.txt    " + (pending ? item.Stdin.Length.ToString() : ""));
            inputTitle.Visible = input.Visible = verified.Visible = approve.Visible = reject.Visible = pending;
            cancel.Visible = executing;
            save.Visible = result!=null && !snapshot.Stopping;
            notice.Set(pending ? "仅运行这份已保存副本，input.txt 用作标准输入。程序可能联网和读取公共文件。" :
                executing ? "可以取消这次运行，编辑器任务将保持打开。" :
                result == null ? "提交、审批和运行相互独立。每次运行都需要你另行批准。" : "显示上次审核的源码、输入和结果。可能与当前编辑不同。停止任务后清除，可另存为文本。");
            ready = pending && !working && !snapshot.Busy && !snapshot.Paused && !snapshot.Stopping &&
                !snapshot.CleanupFailed && snapshot.Approved && snapshot.PairSeconds>0 && task.Valid &&
                (snapshot.Rights & (Rights.Read|Rights.Execute)) == (Rights.Read|Rights.Execute);
            verified.Enabled = reject.Enabled = ready;
            approve.Enabled = ready && verified.Checked;
        }

        private void Reject()
        {
            if (!ready || displayed == null) return;
            try { host.Controller.RejectProgram(task,displayed); host.Report("已拒绝这次程序，未执行。"); }
            catch (Exception ex) { host.Report(ex.Message,true); }
            host.Sync();
        }

        private async void Start()
        {
            if (!ready || !verified.Checked || displayed == null || working) return;
            var owner=host.Controller;
            var expected=task;
            var proposal=displayed;
            working = true;
            verified.Checked = false;
            host.Sync();
            try
            {
                var result=await Task.Run(()=>owner.RunProgram(expected,proposal,true));
                if (!host.IsDisposed && host.Controller==owner && task==expected) host.Report(result.Summary,result.State!="ok");
            }
            catch (Exception ex)
            {
                if (!host.IsDisposed && host.Controller==owner && task==expected) host.Report(ex.Message,true);
            }
            finally
            {
                if (!host.IsDisposed && task==expected) { working=false; host.Sync(); }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) mono.Dispose();
            base.Dispose(disposing);
        }
    }
}
