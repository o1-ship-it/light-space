using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LightSpace
{
    // Created only by a local button. This preview never enters Workspace.LastFrame.
    internal sealed class VerificationDialog : Form
    {
        private readonly Coordinator owner;
        private readonly Workspace task;
        private readonly PictureBox view;
        private readonly Label note;
        private readonly Timer pulse = new Timer { Interval = 120 };
        private readonly Queue<Action<WebSurface>> events = new Queue<Action<WebSurface>>();
        private string document;
        private bool down, working;
        private volatile bool finished;
        private readonly Func<bool> ticket;
        private bool Current() { return !finished && ticket(); }

        internal VerificationDialog(Coordinator owner, Workspace task)
        {
            this.owner = owner;
            this.task = task;
            ticket=owner.LocalTicket(task);
            Text = "本人验证 · bioc-static.cdn.bcebos.com";
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            var area = Screen.PrimaryScreen.WorkingArea;
            ClientSize = new Size(Math.Min(1152,area.Width-60),Math.Min(860,area.Height-100));
            MinimumSize = new Size(480,380);
            view = new PictureBox { Dock=DockStyle.Fill, SizeMode=PictureBoxSizeMode.Zoom };
            Controls.Add(view);
            note = Ui.TextLabel(this, "助手已暂停。请在下方手动验证，完成后关闭此窗口并恢复助手。",14,true);
            note.Dock = DockStyle.Top;
            note.Height = Ui.U(46);
            view.MouseDown += delegate(object s, MouseEventArgs e) {
                if (!down && e.Button==MouseButtons.Left) down = Forward("mousePressed",e.Location);
            };
            view.MouseMove += delegate(object s, MouseEventArgs e) {
                if (down && e.Button==MouseButtons.Left && events.Count<8) Forward("mouseMoved",e.Location);
            };
            view.MouseUp += delegate(object s, MouseEventArgs e) {
                if (down && e.Button==MouseButtons.Left) { down=false; Forward("mouseReleased",e.Location); }
            };
            pulse.Tick += delegate { RefreshView(); };
            Shown += delegate { pulse.Start(); RefreshView(); };
        }

        internal static Point? Pixel(Size size, Point at, bool clamp)
        {
            double scale = Math.Min(size.Width/1152.0,size.Height/800.0);
            if (scale<=0) return null;
            int x=(int)Math.Floor((at.X-(size.Width-1152*scale)/2)/scale);
            int y=(int)Math.Floor((at.Y-(size.Height-800*scale)/2)/scale);
            if (!clamp && (x<0 || y<0 || x>=1152 || y>=800)) return null;
            return new Point(Math.Max(0,Math.Min(1151,x)),Math.Max(0,Math.Min(799,y)));
        }

        private bool Forward(string type, Point point)
        {
            if (finished || document==null || view.Image==null) return false;
            var at = Pixel(view.ClientSize,point,type!="mousePressed");
            if (!at.HasValue) return false;
            var stamp = document;
            events.Enqueue(web=>web.LocalGesture(stamp,type,at.Value,Current));
            RefreshView();
            return true;
        }

        private async void RefreshView()
        {
            if (working || finished || IsDisposed) return;
            working=true;
            Bitmap next=null;
            string stamp=null;
            var batch=events.ToArray();
            events.Clear();
            try
            {
                await Task.Run(()=>owner.Local(task,x=>{
                    if (!Current()) throw new InvalidOperationException("助手已恢复，已关闭验证画面。");
                    foreach (var send in batch) send(x.LocalBrowser);
                    if (!Current()) throw new LiveFailure("expired");
                    next=x.LocalBrowser.LocalView(out stamp);
                    if (!Current()) throw new LiveFailure("expired");
                },null));
                if (IsDisposed || finished) return;
                var old=view.Image;
                view.Image=next;
                next=null;
                if (old!=null) old.Dispose();
                if (document!=stamp) { down=false; events.Clear(); }
                document=stamp;
            }
            catch(Exception ex)
            {
                if (IsDisposed) return;
                finished=true;
                pulse.Stop();
                events.Clear();
                note.Set(ex.Message);
                if (view.Image!=null) { view.Image.Dispose(); view.Image=null; }
                if (ex is LiveFailure && ((LiveFailure)ex).Code=="verification_left") Close();
            }
            finally
            {
                if (next!=null) next.Dispose();
                working=false;
                if (!finished && !IsDisposed && events.Count!=0) RefreshView();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            finished=true;
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            finished=true;
            pulse.Stop();
            events.Clear();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) {
                finished=true;
                pulse.Dispose();
                if (view!=null && view.Image!=null) { view.Image.Dispose(); view.Image=null; }
            }
            base.Dispose(disposing);
        }
    }
}
