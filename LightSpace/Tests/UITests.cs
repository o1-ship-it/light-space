using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal static partial class UITests
    {
        private static string key, folder;
        private static int scale;
        private static ManagerForm manager;
        private static Coordinator owner;
        private static TextWriter log;

        private static void Require(bool ok, string reason) { if (!ok) throw new InvalidOperationException(reason); }

        private static IEnumerable<Control> Children(Control c)
        {
            foreach (Control child in c.Controls)
            {
                yield return child;
                foreach (Control item in Children(child)) yield return item;
            }
        }
        private static T Field<T>(string text) where T : Control
        {
            var match = Children(manager).OfType<T>().FirstOrDefault(c => c.Visible && c.Text == text);
            if (match == null) throw new Exception("Missing visible control " + text);
            return match;
        }
        private static void Act(string name)
        {
            var command = Field<ActionButton>(name);
            Require(command.Enabled, "Control unavailable: " + name);
            command.PerformClick(); // local handler call, no input events are generated
        }

        private static async Task Until(Func<bool> ready, string reason, int timeout = 15000)
        {
            var timer = Stopwatch.StartNew();
            do
            {
                manager.Sync();
                if (ready()) return;
                await Task.Delay(60);
            } while (timer.ElapsedMilliseconds < timeout);
            throw new TimeoutException(reason + " / " + String.Join(" | ", owner.History().Take(5)));
        }

        private static async Task Snapshot(string name, Form window = null)
        {
            await Task.Delay(170);
            if (window == null) window = manager;
            DesktopNative.VerifyDesktop(PrivateDesktop.Name(key));
            uint pid;
            DesktopNative.GetWindowThreadProcessId(window.Handle, out pid);
            Require(pid == DesktopNative.GetCurrentProcessId(), "Unexpected screenshot owner");
            window.Refresh();
            using (var image = new Bitmap(window.ClientSize.Width, window.ClientSize.Height, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(image))
                {
                    var dc = g.GetHdc();
                    try { Require(DesktopNative.PrintWindow(window.Handle, dc, 3), "No isolated UI frame"); }
                    finally { g.ReleaseHdc(dc); }
                }
                var colors = new HashSet<int>();
                for (int y = 0; y < image.Height; y += 11)
                    for (int x = 0; x < image.Width; x += 11) colors.Add(image.GetPixel(x, y).ToArgb());
                Require(colors.Count > 24, "Blank UI frame " + name);
                image.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
                log.WriteLine("Frame {0} ({1}x{2})", name, image.Width, image.Height);
            }
            var controls = Children(window).Where(x => x.Visible && (x is Button || x is CheckBox || x is ComboBox)).ToArray();
            foreach (Control c in controls)
            {
                if (c.Bounds.Bottom > c.Parent.ClientSize.Height + 1 || c.Bounds.Right > c.Parent.ClientSize.Width + 1 ||
                    c.Left < -1 || c.Top < -1 || c.Width < Ui.U(22) || c.Height < Ui.U(18))
                    throw new Exception("Out of bounds " + c.Text + " " + c.Bounds + " parent " + c.Parent.ClientSize);
                foreach (var other in controls.Where(o => o.Parent == c.Parent && o != c))
                    Require(!other.Bounds.IntersectsWith(c.Bounds), "Overlapping controls: " + other.Text + " / " + c.Text);
            }
        }

        private static async Task Stop()
        {
            Act("立即停止");
            await Until(() => owner.State().CleanupFailed || owner.State().Space == null && !owner.State().Stopping && Field<ActionButton>("快速体验").Enabled, "Stop");
            Require(!owner.State().CleanupFailed && owner.State().Code == null, "Incomplete cleanup / "+String.Join(" | ",owner.History().Take(3)));
        }

        private static async Task Push()
        {
            using (var client = new Client())
            {
                Denied(await Task.Run(() => client.Raw("request_access", new { mode = "note", purpose = "核对执行账户",
                    permissions = new[] { "read" }, duration_minutes = 1, require_agent = true })), "identity_mismatch");
                manager.Sync();
                Require(owner.State().Request == null && owner.State().Code == null && !owner.State().Approved,
                    "Agent-only request reached current-account approval");
                var request = new { mode = "note", purpose = "查看一张便笺截图，更新正文并核对结果", permissions = new[] { "view", "write", "read" }, duration_minutes = 2 };
                var ask = await Task.Run(() => client.Tool("request_access", request));
                manager.Sync();
                Require(Field<ActionButton>("核对并授权").Enabled && !owner.State().Approved, "Push did not reach workbench");
                Act("核对并授权");
                Require(Field<Label>((string)ask["code"]).Visible && Field<Label>("助手说明    " + request.purpose).Visible, "Wrong push");
                Require(Field<CheckBox>("获取画面").Checked && Field<CheckBox>("仅限一张").Checked &&
                    !Field<CheckBox>("仅限一张").Enabled && Field<CheckBox>("更新便笺").Checked &&
                    !Field<CheckBox>("结束任务").Enabled && !Field<CheckBox>("结束任务").Checked, "Wrong proposed rights");
                var choice = Children(manager.Access).OfType<ComboBox>().Single(c => c.Visible);
                Require(choice.SelectedIndex == 1, "Unexpected duration");
                await Snapshot("10-push");
                bool refused = false;
                try { owner.Authorize((string)ask["code"], Rights.View, false); } catch (InvalidOperationException) { refused = true; }
                Require(refused && !owner.State().Approved, "One frame restriction bypassed");
                choice.SelectedIndex = 0;
                Field<CheckBox>("更新便笺").Checked = false;
                Act("批准授权");
                var status = await Task.Run(() => client.Tool("get_workspace_status", new { }));
                Require(owner.State().Rights == (Rights.View | Rights.Read) && owner.State().OneFrame &&
                    (int)status["expiresIn"] <= 60, "Wrong grant");
                await Snapshot("11-pushed-grant");
                Act("撤销连接");
            }
            using (var client = new Client())
            {
                var request = new { mode = "note", purpose = "观察便笺变化", permissions = new[] { "view" }, duration_minutes = 5, one_frame = false };
                await Task.Run(() => client.Tool("request_access", request));
                manager.Sync();
                Require(!Field<CheckBox>("仅限一张").Checked && Field<CheckBox>("仅限一张").Enabled &&
                    !Field<CheckBox>("读取便笺").Checked, "Stale approval or multi-frame request");
                Act("拒绝");
                Require(owner.State().Code == null && owner.State().Request == null, "Rejected proposal retained");
                await Task.Delay(650);
                var next = await Task.Run(() => client.Tool("request_access", request));
                manager.Sync();
                Require(Equals(next["code"], owner.State().Code) && !owner.State().Approved, "Stale pipe after refusal");
                Act("拒绝");
            }
            log.WriteLine("PASS: agent-only request rejected, push notification, reduced grant, duration, one-frame, reject");
        }

        private static async Task Note()
        {
            Act("快速体验");
            await Until(() => owner.State().Space != null && owner.State().Space.LastFrame != null && !owner.State().Busy, "Note preview");
            var t = owner.State().Space;
            Require(t.Kind == SpaceKind.Note && t.Page == 1 && !t.IsAgent && Field<Label>("当前账户").Visible,
                "Expected current-account sample note");
            await Snapshot("02-note");
            if (scale == 100)
            {
                UsageSample.Snapshot(log, t);
                var original = t.LastFrame;
                manager.Work.Enlarge();
                var enlarged = manager.OwnedForms.OfType<FrameViewer>().Single();
                await Snapshot("enlarged", enlarged);
                Children(enlarged).OfType<ActionButton>().Single(b => b.Text == "实际大小").PerformClick();
                Require(Children(enlarged).OfType<PictureBox>().Single().Size == new Size(original.Width, original.Height) &&
                        t.LastFrame == original, "Original size should not trigger capture");
                enlarged.Close();
            }
            await Push();
            manager.Navigate(1);
            await manager.Access.Ask();
            await Until(() => owner.State().Code != null, "Local demo");
            await Snapshot("03-authorize");
            Require(Field<CheckBox>("获取画面").Checked && Field<CheckBox>("仅限一张").Checked &&
                !Field<CheckBox>("更新便笺").Checked, "Grant defaults");
            Act("批准授权");
            await manager.Access.Test("capture");
            Require(owner.State().Rights == Rights.None, "Single use not consumed");
            Require(Field<ActionButton>("查看结果").Enabled, "Missing received image");
            await Snapshot("04-approved");
            await manager.Access.Test("capture");
            Require(owner.History().Any(row => row.Contains("not_granted")), "Repeated view unexpectedly granted");
            Field<CheckBox>("更新便笺").Checked = true;
            Field<CheckBox>("读取便笺").Checked = true;
            Act("更新授权");
            Act("暂停助手");
            await manager.Access.Test("write");
            Require(owner.History().Any(row => row.EndsWith("paused")) && t.Title == "本周计划", "Pause did not deny change");
            Act("恢复助手");
            await manager.Access.Test("write");
            Require(t.Title == "已通过连接测试", "Local demo editing");
            Act("撤销连接");
            Require(owner.State().Code == null && t.Valid, "Revocation should keep the local task");
            manager.Navigate(0);
            await Until(() => t.LastFrame != null && !owner.State().Busy, "Update preview");
            await Stop();
            log.WriteLine("PASS: real manager quick launch, preview, MCP demo, one frame, refusal, pause, resume, edit, revoke, stop");
        }

        private static void Denied(Map reply, string code)
        {
            object[] parts = (object[])reply["content"];
            Require(Equals(Wire.Field(reply, "isError"), true) && parts.Length == 1 &&
                ((string)((Map)parts[0])["text"]).StartsWith(code + " ", StringComparison.Ordinal), "Expected denial " + code);
        }

        // Run the real card's modal selection on the private test thread. No host windows,
        // global input events, account setup or fallback to the current account.
        private static void ChooseAgentNote()
        {
            DesktopNative.VerifyDesktop(PrivateDesktop.Name(key));
            using (var timer = new Timer { Interval = 60 })
            {
                timer.Tick += delegate
                {
                    var sheet = Application.OpenForms.OfType<TaskDialog>().SingleOrDefault(f => f.Visible && f.Owner == manager);
                    if (sheet == null) return;
                    timer.Stop();
                    var fields = Children(sheet).ToArray();
                    var use = fields.OfType<CheckBox>().Single(c => c.Text.Contains("LightSpaceAgent"));
                    var start = fields.OfType<ActionButton>().Single(c => c.Text == "启动任务");
                    Require(use.Checked && start.Enabled, "A ready, bound LightSpaceAgent is required for --ui-agent");
                    fields.OfType<TextBox>().Single(c => c.AccessibleName == "标题").Text = "轻境联调";
                    fields.OfType<TextBox>().Single(c => c.AccessibleName == "正文").Text = "这是一张独立账户测试便笺。";
                    start.PerformClick();
                    Require(sheet.DialogResult == DialogResult.OK && sheet.Choices.UseAgent, "Wrong account in task selector");
                };
                timer.Start();
                Act("后台便笺");
            }
        }

        private static async Task AgentNote()
        {
            manager.ClientSize = scale == 100 ? Ui.Size(1036, 688) : Ui.Size(788, 466);
            ChooseAgentNote();
            await Until(() => owner.State().Space != null && owner.State().Space.LastFrame != null && !owner.State().Busy,
                "Independent note preview", 40000);
            var t = owner.State().Space;
            var original = t.LastFrame;
            const string badge = "独立账户  ·  LightSpaceAgent";
            Require(t.Valid && t.Kind == SpaceKind.Note && t.IsAgent && Field<Label>(badge).Visible &&
                original.Source.Contains("便笺画布") && original.Width == 960 && original.Height == 600, "Unexpected note surface");
            var meta = Children(manager.Work).OfType<Label>().Single(c => c.Visible && c.Text.Contains("点击画面放大"));
            Require(TextRenderer.MeasureText(meta.Text, meta.Font).Width <= meta.Width, "Clipped agent preview caption");
            await Snapshot("14-agent-note");
            if (scale == 100) UsageSample.Snapshot(log, t);
            using (var client = new Client())
            {
                var request = new { mode = "note", purpose = "核对一张便笺画面，更新正文后读回确认", require_agent = true,
                    permissions = new[] { "view", "read", "write" }, duration_minutes = 2, one_frame = true };
                var ask = await Task.Run(() => client.Tool("request_access", request));
                manager.Sync();
                Require(Equals(ask["state"], "pending") && Equals(ask["requireAgent"], true) &&
                    !ask.ContainsKey("workspace_id") && !owner.State().Approved, "Unexpected grant before approval");
                Denied(await Task.Run(() => client.Raw("read_note", new { workspace_id = "pending" })), "awaiting_approval");
                Act("核对并授权");
                Require(Field<Label>((string)ask["code"]).Visible && Field<Label>(badge).Visible &&
                    Children(manager.Access).OfType<Label>().Any(c => c.Visible && c.Text.Contains("仅限独立账户")) &&
                    Field<CheckBox>("获取画面").Checked && Field<CheckBox>("仅限一张").Checked &&
                    !Field<CheckBox>("仅限一张").Enabled && Field<CheckBox>("读取便笺").Checked &&
                    Field<CheckBox>("更新便笺").Checked && !Field<CheckBox>("结束任务").Enabled, "Wrong approval scope");
                await Snapshot("15-agent-approve");
                Act("批准授权");
                var status = await Task.Run(() => client.Tool("get_workspace_status", new { }));
                Require(Equals(status["state"], "connected") && Equals(status["executionIdentity"], "light_space_agent") &&
                    Equals(status["workspace_id"], t.Id) && Equals(status["oneFrame"], true) && (int)status["expiresIn"] <= 120 &&
                    owner.State().Rights == (Rights.View | Rights.Read | Rights.Write), "Wrong account or grant");
                var task = new { workspace_id = (string)status["workspace_id"] };
                var read = await Task.Run(() => client.Tool("read_note", task));
                Require(Equals(read["title"], "轻境联调") && Equals(read["body"], "这是一张独立账户测试便笺。"), "Wrong note");
                var frame = await Task.Run(() => client.Tool("capture_workspace", task));
                Require(((byte[])frame["png"]).SequenceEqual(original.Png) && original.Png.SequenceEqual(t.LastFrame.Png) &&
                    owner.State().Rights == (Rights.Read | Rights.Write), "Preview mismatch or one-frame scope not consumed");
                Denied(await Task.Run(() => client.Raw("capture_workspace", task)), "not_granted");
                var edit = new { task.workspace_id, title = "便笺已更新", body = "你好，轻境！这是第一次 Codex 联调测试。" };
                await Task.Run(() => client.Tool("update_note", edit));
                read = await Task.Run(() => client.Tool("read_note", task));
                Require(Equals(read["title"], edit.title) && Equals(read["body"], edit.body) && t.LastFrame == null,
                    "Readback failed or previous preview still cached");
                Act("返回工作台");
                await Until(() => t.LastFrame != null && !owner.State().Busy, "Updated agent preview");
                Require(t.Valid && !original.Png.SequenceEqual(t.LastFrame.Png) && Field<Label>(badge).Visible, "Stale agent preview");
                await Snapshot("16-agent-updated");
                Act("连接授权");
                Act("撤销连接");
                Require(t.Valid && owner.State().Code == null && owner.State().Rights == Rights.None, "Revocation scope");
                // An in-flight pipe may see either the broker rejection or the local disconnect first.
                var revoked = await Task.Run(() => client.Raw("read_note", task));
                Require(Equals(Wire.Field(revoked, "isError"), true) && ((object[])revoked["content"]).Length == 1,
                    "Read after revocation");
                var disconnected = await Task.Run(() => client.Tool("get_workspace_status", new { }));
                Require(Equals(disconnected["state"], "disconnected") && !disconnected.ContainsKey("workspace_id"), "Still connected");
                Denied(await Task.Run(() => client.Raw("read_note", task)), "not_connected");
            }
            await Stop();
            Require(!t.Valid, "Agent note survived stop");
            log.WriteLine("PASS: real LightSpaceAgent selector, required identity, manual MCP approval, executionIdentity=light_space_agent");
            log.WriteLine("PASS: matching 960x600 note PNG, one-frame denial, edit/readback, UI refresh, revocation, stop");
        }

        private static async Task Files(bool agent = false)
        {
            await manager.BeginTask(new Options { Kind = SpaceKind.Files, UseAgent = agent, SampleFiles = true, AllowOutputs = true });
            await Until(() => Children(manager).OfType<TextBox>().Any(b => b.Visible && b.Text.Length > 0), "File preview");
            var t = owner.State().Space;
            Require(t.IsAgent == agent, "Unexpected account for file sample");
            UsageSample.Snapshot(log, t);
            manager.Navigate(1);
            await manager.Access.Ask();
            Field<CheckBox>("新建暂存结果").Checked = true;
            Act("批准授权");
            await manager.Access.Test("write");
            Require(t.Outputs.Length == 1, "Missing demo output");
            manager.Navigate(0);
            var list = Children(manager.Work).OfType<ListBox>().Single(x => x.Visible);
            list.SelectedIndex = t.Inputs.Length;
            await Until(() => Field<ActionButton>("另存结果").Enabled, "Review staged file");
            await Snapshot(agent ? "17-agent-files" : "05-files");
            string path = Path.Combine(folder, "result.md");
            await Task.Run(() => owner.Local(t, x => x.Export(t.Outputs[0], path), "本机另存审阅结果"));
            Require(File.ReadAllText(path).Contains("试用结果"), "Wrong export");
            await Stop();
            log.WriteLine("PASS: file preview, write, review and export");
        }

        private static async Task Reader(bool agent = false)
        {
            await manager.BeginTask(new Options { Kind = SpaceKind.Reader, UseAgent = agent });
            var t = owner.State().Space;
            Require(t != null && t.IsAgent == agent, "Unexpected reader identity");
            await Until(() => t.LastFrame != null, "Render first page");
            Require(!agent || t.LastFrame.Source.Contains("静态正文"), "Incorrect independent renderer");
            await Snapshot(agent ? "18-agent-reader" : "06-reader");
            UsageSample.Snapshot(log, t);
            var before = t.LastFrame;
            var next = Children(manager.Work).OfType<ActionButton>().Single(b => b.Visible && b.AccessibleName == "下一个");
            next.PerformClick();
            await Until(() => t.Page == 2 && t.LastFrame != null && t.LastFrame != before, "Next article");
            Require(!before.Png.SequenceEqual(t.LastFrame.Png), "Stale page");
            await Stop();
            log.WriteLine("PASS: independent offline reader and page changes");
        }

        private sealed class PaintedForm : Form
        {
            protected override bool ShowWithoutActivation { get { return true; } }
            internal PaintedForm(Color color, string marker)
            {
                AutoScaleMode = AutoScaleMode.None;
                FormBorderStyle = FormBorderStyle.None;
                Text = "轻境 · 同名测试";
                ShowInTaskbar = false;
                BackColor = color;
                StartPosition = FormStartPosition.Manual;
                Bounds = new Rectangle(30, 60, 640, 385);
                Paint += delegate(object sender, PaintEventArgs e)
                {
                    Ui.Mark(e.Graphics, Glyph.Brand, Color.White, 51, 50, 63);
                    Ui.Draw(e.Graphics, marker, 30, true, Color.White, new Rectangle(56, 146, 520, 54));
                    Ui.Draw(e.Graphics, "轻境   /   独立桌面测试窗口", 19, false, Color.White, new Rectangle(56, 206, 500, 42));
                };
            }
        }

        internal static int Fixture(string testKey)
        {
            DesktopNative.VerifyDesktop(PrivateDesktop.Name(testKey));
            Ui.Start(1);
            using (var a = new PaintedForm(Ui.Accent, "窗口 A   ·   已被 B 遮挡"))
            using (var b = new PaintedForm(Ui.Tones[2], "窗口 B   ·   盖在 A 上面"))
            using (var timer = new Timer { Interval = 60000 })
            {
                timer.Tick += delegate { a.Close(); };
                a.Shown += delegate
                {
                    b.Show();
                    a.Refresh();
                    b.Refresh();
                    File.WriteAllText(Path.Combine(PrivateDesktop.Output(testKey), "ready.txt"), a.Handle.ToInt64().ToString());
                    timer.Start();
                };
                Application.Run(a);
            }
            return 0;
        }

        private static async Task Window()
        {
            using (var fixture = new PrivateDesktop(key, false, scale))
            {
                var path = Path.Combine(folder, "ready.txt");
                await Until(() => File.Exists(path), "Fixture");
                await Task.Delay(200);
                IntPtr target = new IntPtr(Int64.Parse(File.ReadAllText(path)));
                var twins = WindowTarget.List(fixture.Id);
                Require(twins.Length == 2 && twins[0].Title == twins[1].Title, "Two matching windows");
                using (var picker = new TaskDialog(SpaceKind.Window))
                {
                    DesktopNative.VerifyDesktop(PrivateDesktop.Name(key));
                    picker.Show(manager);
                    await Task.Delay(150);
                    var list = Children(picker).OfType<ListBox>().Single();
                    Require(list.Items.Count == 2, "Only test candidates may appear");
                    list.SelectedIndex = list.Items.Cast<WindowTarget>().ToList().FindIndex(x => x.Handle == target);
                    Require(list.SelectedIndex >= 0, "Wrong candidates");
                    await Snapshot("07-pick", picker);
                    Children(picker).OfType<ActionButton>().Single(b => b.Text == "启动任务").PerformClick();
                    Require(picker.Choices.Target != null && picker.Choices.Target.Handle == target, "Window chooser failed");
                    picker.Close();
                    await manager.BeginTask(picker.Choices);
                }
                var t = owner.State().Space;
                Require(t != null && t.Kind == SpaceKind.Window && !t.IsAgent, "Window task must use current account");
                await Until(() => t.LastFrame != null, "Window frame");
                var before = t.LastFrame;
                using (var image = new Bitmap(new MemoryStream(before.Png)))
                    Require(image.GetPixel(220, 50).ToArgb() == Ui.Accent.ToArgb(), "Cover pixels in target");
                await Snapshot("08-window");
                Field<CheckBox>("每 2 秒观察").Checked = true;
                await Until(() => t.LastFrame != null && t.LastFrame != before && !owner.State().Busy, "No timed observation");
                manager.Navigate(1);
                var still = t.LastFrame;
                await Task.Delay(2400);
                Require(still == t.LastFrame, "Observation continued while preview hidden");
                await manager.Access.Ask();
                Act("批准授权");
                await manager.Access.Test("capture");
                Require(owner.State().Rights == Rights.None && t.LastFrame != still, "MCP target not captured");
                Act("撤销连接");
                await Task.Run(() => PermissionTests.RenewWindow(owner));
                log.WriteLine("PASS: one authorized alias, no window title, fresh ID per grant, stale ID denied");
                using (var client = new Client())
                {
                    await Task.Run(() => client.Tool("request_access",new {mode="window",require_agent=false,
                        permissions=new[]{"view"},duration_minutes=3,purpose="初次只看合成窗"}));
                    manager.Sync();
                    Act("批准授权");
                    Require(owner.State().Rights==Rights.View && (t.Available & Rights.Read)==0,"view only");
                    var change = new {mode="window",require_agent=false,workspace_id=t.Id,
                        permissions=new[]{"view","read","interact"},duration_minutes=3,purpose="读取并填写原窗"};
                    await Task.Run(() => client.Tool("request_access", change));
                    manager.Sync();
                    Require(Field<CheckBox>("读本窗控件").Checked && Field<CheckBox>("填写和调用控件").Checked &&
                        Field<ActionButton>("批准操作").Enabled && !owner.State().Approved,"missing clear scope decision");
                    await Snapshot("window-change");
                    Act("拒绝新增");
                    Require(owner.State().Rights==Rights.View && (t.Available & Rights.Read)==0,"decline expanded access");
                    await Task.Run(() => client.Tool("request_access", change));
                    manager.Sync();
                    Field<CheckBox>("填写和调用控件").Checked = false;
                    manager.Sync();
                    Act("批准读取");
                    Require(owner.State().Changing && !owner.State().Approved && (t.Available & Rights.Read)==0,
                        "manager process must not be shared for control");
                    Act("拒绝新增");
                    Act("撤销连接");
                }
                manager.Navigate(0);
                Field<CheckBox>("每 2 秒观察").Checked = false;
            }
            await Until(() => owner.State().Space == null && !owner.State().Stopping, "Target exit revocation");
            Require(owner.State().Code == null && !owner.State().CleanupFailed, "Window lease not cleared");
            log.WriteLine("PASS: chooser, same title, covered target, pixel provenance, timed observation, hidden view, MCP and target exit");
            using (var job = DesktopNative.NewJob(privateBrowser:true))
            {
                string root=AppDomain.CurrentDomain.BaseDirectory;
                var child=DesktopNative.LaunchChild(job,Path.Combine(root,"FixtureControls.exe"),"",
                    DesktopNative.LocalDesktopPath(PrivateDesktop.Name(key)),root,null);
                try
                {
                    WindowTarget window=null;
                    await Until(() =>
                    {
                        try { window=WindowTarget.List((int)child.pid).SingleOrDefault(w=>w.Title=="轻境测试样本"); }
                        catch (FrameException e) { if (e.Code!=FrameError.Unavailable) throw; }
                        return window!=null;
                    },"control fixture");
                    await manager.BeginTask(new Options { Kind=SpaceKind.Window,Target=window,Minutes=3 });
                    await Until(()=>owner.State().Space!=null && !owner.State().Busy,"control fixture started");
                    manager.Navigate(1);
                    var t=owner.State().Space;
                    using (var client = new Client())
                    {
                        await Task.Run(() => client.Tool("request_access",new {mode="window",require_agent=false,
                            permissions=new[]{"view"},duration_minutes=3,purpose="初次只看合成窗"}));
                        manager.Sync();
                        Act("批准授权");
                        Require(owner.State().Rights==Rights.View && (t.Available & Rights.Read)==0,"view only");
                        var change = new {mode="window",require_agent=false,workspace_id=t.Id,
                            permissions=new[]{"view","read","interact"},duration_minutes=3,purpose="读取并填写原窗"};
                        await Task.Run(() => client.Tool("request_access", change));
                        manager.Sync();
                        Require(Field<CheckBox>("读本窗控件").Checked && Field<CheckBox>("填写和调用控件").Checked &&
                            Field<ActionButton>("批准操作").Enabled && !owner.State().Approved,"missing clear scope decision");
                        Require(Field<Label>("待确认。原权限已暂挂，批准也不会延长原截止时间。").Visible,
                            "previous approval banner still shown");
                        await Snapshot("window-approval");
                        Act("拒绝新增");
                        Require(owner.State().Rights==Rights.View && (t.Available & Rights.Read)==0,"decline expanded access");
                        await Task.Run(() => client.Tool("request_access", change));
                        manager.Sync();
                        Field<CheckBox>("填写和调用控件").Checked = false;
                        manager.Sync();
                        Act("批准读取");
                        Require(owner.State().Rights==(Rights.View|Rights.Read) && owner.State().Space==t,"read-only change");
                        await Task.Run(() => client.Tool("request_access", change));
                        manager.Sync();
                        Act("批准操作");
                        Require(owner.State().Rights==(Rights.View|Rights.Read|Rights.Interact) && owner.State().Space==t,"control change");
                        Act("撤销连接");
                        log.WriteLine("PASS: window UI reject, narrow to read, then explicitly grant interaction");
                    }
                    // Insert an amendment between rendering and handling a revoke click.
                    // No timer sync until we explicitly request it.
                    foreach(bool refresh in new[]{false,true})
                    {
                        var local=new Connection();
                        var original=new{mode="window",require_agent=false,duration_minutes=2,
                            permissions=new[]{"read"},purpose="核对原窗"};
                        owner.Invoke(local,"request_access",Wire.Decode(Wire.Encode(original)));
                        manager.Sync();
                        Act("批准授权");
                        Require(owner.State().Approved,"grant before revoke");
                        manager.Sync();
                        var amend=new{mode="window",require_agent=false,duration_minutes=2,workspace_id=t.Id,
                            permissions=new[]{"read","interact"},purpose="撤销竞争测试"};
                        owner.Invoke(local,"request_access",Wire.Decode(Wire.Encode(amend)));
                        Require(owner.State().Changing,"amend before stale click");
                        if (refresh) manager.Sync();
                        Act(refresh ? "撤销全部" : "撤销连接");
                        Require(local.Released && owner.State().Code==null && !owner.CanDeliver(local),"stale UI missed revoke");
                    }
                    log.WriteLine("PASS: revoke from old UI and current UI cancels both grant and pending amendment");
                }
                finally { DesktopNative.CloseHandle(child.process); }
            }
            await Until(() => owner.State().Space==null && !owner.State().Stopping,"control fixture exited");
        }

        private static void ChooseLive(bool browser)
        {
            DesktopNative.VerifyDesktop(PrivateDesktop.Name(key));
            using (var timer = new Timer { Interval = 60 })
            {
                timer.Tick += delegate
                {
                    var sheet = Application.OpenForms.OfType<LiveDialog>().SingleOrDefault(f => f.Visible && f.Owner == manager);
                    if (sheet == null) return;
                    timer.Stop();
                    var list = Children(sheet).OfType<ComboBox>().First(c => c.AccessibleName != "任务时长");
                    Require(list.SelectedIndex == 0, "Unrequested account or program");
                    if (!browser)
                    {
                        var independent=Children(sheet).OfType<CheckBox>().Single(b=>b.Text.Contains("LightSpaceAgent"));
                        Require(independent.Checked,"Current account should require an explicit choice");
                        independent.Checked=false;
                        list.SelectedIndex=4;
                    }
                    var button = Children(sheet).OfType<ActionButton>().Single(b => b.Text == "启动任务");
                    Require(button.Enabled, "Live backend not configured");
                    button.PerformClick();
                    Require(sheet.Choices.UseAgent == browser && (browser ? sheet.Choices.Engine == "firefox" :
                        sheet.Choices.Program == ApplicationChannel.Demo), "Wrong live selection");
                };
                timer.Start();
                Act(browser ? "后台浏览器" : "后台应用");
            }
        }

        private static async Task ControlAction(string label, string value)
        {
            var done = new TaskCompletionSource<bool>();
            using (var timer = new Timer { Interval = 70 })
            {
                timer.Tick += async delegate
                {
                    var sheet = Application.OpenForms.OfType<ControlDialog>().SingleOrDefault(f => f.Visible && f.Owner == manager);
                    if (sheet == null) return;
                    timer.Stop();
                    try
                    {
                        DesktopNative.VerifyDesktop(PrivateDesktop.Name(key));
                        var list = Children(sheet).OfType<ListBox>().Single();
                        int i = Enumerable.Range(0, list.Items.Count).First(n => list.Items[n].ToString().Contains(label));
                        list.SelectedIndex = i;
                        if (value != null)
                        {
                            Children(sheet).OfType<TextBox>().Single().Text = value;
                            await Snapshot("24-controls", sheet);
                        }
                        Children(sheet).OfType<ActionButton>().Single(c => c.Text == (value == null ? "执行一次" : "替换文字")).PerformClick();
                        done.SetResult(true);
                    }
                    catch (Exception ex) { sheet.Close(); done.SetException(ex); }
                };
                timer.Start();
                Act("操作控件");
                if (await Task.WhenAny(done.Task, Task.Delay(8500)) != done.Task) throw new TimeoutException("Live control panel unavailable");
                await done.Task;
            }
        }

        private static bool PreviewReady()
        {
            // The worker publishes the frame before the continuation has
            // restored the controls on the form's message loop. Check both.
            var state = owner.State();
            return state.Space != null && state.Space.LastFrame != null && !state.Busy &&
                Field<ActionButton>("刷新").Enabled && Field<ActionButton>("操作控件").Enabled;
        }

        private static async Task Interactive(bool browser)
        {
            manager.ClientSize = scale == 100 ? Ui.Size(1036, 688) : Ui.Size(788, 466);
            manager.Navigate(0);
            ChooseLive(browser);
            await Until(PreviewReady, "No live preview", 36000);
            var task = owner.State().Space;
            var first = task.LastFrame;
            Require(task.IsLive && task.IsAgent == browser, "Wrong live identity");
            await Snapshot(browser ? "20-browser" : "23-application");
            if (browser)
            {
                using (var client = new Client())
                {
                    var ask = await Task.Run(() => client.Tool("request_access", new { mode = "browser", purpose = "在城市书架查找杭州，取一张图确认",
                        duration_minutes = 2, permissions = new[] {"read","view","interact","navigate"}, require_agent = true }));
                    manager.Sync();
                    Act("核对并授权");
                    var read = Field<CheckBox>("读文字和控件");
                    var operate = Field<CheckBox>("填写和调用控件");
                    Require(operate.Checked && read.Checked && Field<CheckBox>("切换站点和滚动").Checked &&
                        Field<Label>((string)ask["code"]).Visible, "Wrong live proposal");
                    read.Checked = false;
                    manager.Sync();
                    Require(!operate.Checked && !operate.Enabled, "Interaction without reading");
                    read.Checked = true;
                    manager.Sync();
                    operate.Checked = true;
                    Field<CheckBox>("切换站点和滚动").Checked = false;
                    manager.Sync();
                    await Snapshot("21-browser-approval");
                    Act("批准授权");
                    Require(owner.State().Rights == (Rights.Read | Rights.View | Rights.Interact), "Wrong live rights");
                    await Task.Run(delegate
                    {
                        string id = (string)client.Tool("get_workspace_status", new { })["workspace_id"];
                        var result = client.Tool("inspect_controls", new {workspace_id=id,offset=0});
                        var field = ((object[])result["controls"]).Cast<Map>().Single(e => Equals(e["action"],"set_text"));
                        client.Tool("set_control_text", new {workspace_id=id, control_id=field["control_id"], value="杭州"});
                        result = client.Tool("inspect_controls", new {workspace_id=id,offset=0});
                        var button = ((object[])result["controls"]).Cast<Map>().Single(e => Equals(e["name"],"查找"));
                        client.Tool("invoke_control", new {workspace_id=id,control_id=button["control_id"]});
                        var shot = client.Tool("capture_workspace", new {workspace_id=id});
                        Require(((byte[])shot["png"]).SequenceEqual(task.LastFrame.Png), "Live PNG mismatch");
                    });
                    manager.Sync();
                    Act("撤销连接");
                    manager.Navigate(0);
                }
            }
            else
            {
                await ControlAction("便笺内容","来自轻境后台桌面的问候");
                await Until(() => task.Revision >= 1 && PreviewReady(), "App text refresh");
                await ControlAction("生成预览",null);
            }
            await Until(() => task.Revision >= 2 && PreviewReady(), "Live view refresh");
            Require(!task.LastFrame.Png.SequenceEqual(first.Png), "Live pixels stale");
            await Snapshot(browser ? "22-browser-updated" : "25-application-updated");
            manager.Work.Enlarge();
            var large = manager.OwnedForms.OfType<FrameViewer>().Single();
            Require(large.Text.Contains(task.IsAgent ? "独立账户  ·  LightSpaceAgent" : "当前账户"), "Missing running identity");
            var follow = Children(large).OfType<CheckBox>().Single(c => c.Text == "每 2 秒观察");
            var small = Field<CheckBox>("每 2 秒观察");
            var previous = task.LastFrame;
            Require(!follow.Checked && !small.Checked && large.Displayed == previous, "Unexpected polling on enlarge");
            follow.Checked = true;
            Require(small.Checked && task.LastFrame == previous, "Viewer must share the existing timer");
            await Until(() => PreviewReady() && task.LastFrame != previous && task.LastFrame == large.Displayed,
                "Viewer did not receive the live frame");
            var pause = Children(large).OfType<ActionButton>().Single(c => c.Text == "暂停助手");
            pause.PerformClick();
            Require(owner.State().Paused && pause.Text == "恢复助手", "No pause from enlarged view");
            pause.PerformClick();
            Require(!owner.State().Paused && pause.Text == "暂停助手", "No resume from enlarged view");
            await Snapshot(browser ? "26-browser-follow" : "26-app-follow", large);
            if (browser)
            {
                int revision = task.Revision;
                Act("回起始页");
                await Until(() => task.Revision > revision && PreviewReady() && large.Displayed == task.LastFrame,
                    "Return to starting page");
                Require(((string)task.Inspect(0)["text"]).Contains("全部书目 · 3 本"), "Starting page not restored");
            }
            follow.Checked = false;
            var frozen = large.Displayed;
            Require(!small.Checked && frozen != null, "Observation not stopped");
            Act("刷新");
            await Until(() => PreviewReady() && task.LastFrame != frozen, "Manual refresh");
            Require(large.Displayed == frozen, "Frozen frame silently replaced");
            large.Sync(null, false, true, false, true);
            Require(large.Displayed == null && !follow.Enabled &&
                !Children(large).OfType<ActionButton>().Single(b => b.Text == "保存图片").Enabled, "Unavailable viewer retained a frame");
            large.Close();
            log.WriteLine("PASS: enlarged preview follows shared frame, pause/resume and frozen snapshot");
            await Stop();
            log.WriteLine("PASS: live task, dedicated desktop, scoped controls, revised frame, clean stop");
        }

        private static async Task Check()
        {
            manager.ClientSize = Ui.Size(1036, 688);
            await Snapshot("01-home");
            foreach(bool agent in new[]{false,true})
            foreach(bool cross in new[]{false,true})
            using(var client=new Client())
            {
                manager.ClientSize=scale==100 ? Ui.Size(1036,688) : Ui.Size(788,466);
                var request=new Map {{"mode","browser"},{"execution_mode","current_user"},{"browser_engine","edge"},
                    {"start_url","https://www.baidu.com/"},{"prepare",true},{"require_agent",false},
                    {"purpose","在百度搜索轻境并截取一张结果图"},{"duration_minutes",5},{"one_frame",true},
                    {"permissions",new object[]{"view","read","interact"}}};
                if (agent)
                {
                    request["execution_mode"]="independent";
                    request["require_agent"]=true;
                    request.Remove("browser_engine");
                }
                if (cross) request["network_scope"]="public_https";
                var pending=await Task.Run(()=>client.Tool("request_access",request));
                manager.Sync();
                var launch=Children(manager).OfType<ActionButton>().Single(x=>x.Visible &&
                    x.Text.StartsWith(agent?"批准 Firefox":"批准 Edge"));
                if (agent) Require(Children(manager).OfType<Label>().Any(x=>x.Visible && x.Text.Contains("LightSpaceAgent"))
                    && !launch.Text.Contains("验证站点"),"Wrong Firefox identity or challenge scope");
                Require(launch.Enabled && (cross ? launch.Text.Contains("跨站 HTTPS") : agent || launch.Text.Contains("含验证站点")) &&
                    Equals(pending["network_scope"],cross?"public_https":null) && owner.State().Space==null,
                    "Hidden network scope");
                await Snapshot(agent ? (cross?"firefox-public":"firefox-site") : cross?"browser-public":"browser-verification");
                Act("拒绝");
                Require(owner.State().Code==null && owner.State().Space==null,"Decline created task");
            }
            manager.ClientSize=Ui.Size(1036,688);
            foreach (bool web in new[] { true,false })
            using (var picker = new LiveDialog(web))
            {
                picker.Show(manager);
                await Snapshot(web ? "19-browser-pick" : "23-application-pick", picker);
                var choice = Children(picker).OfType<ComboBox>().Single(c => c.AccessibleName != "任务时长");
                Require(choice.SelectedIndex == 0, "Unexpected live default");
                choice.SelectedIndex = web ? 1 : 3;
                if (!web) Require(!Children(picker).OfType<ActionButton>().Single(c => c.Text == "启动任务").Enabled, "Untrusted path");
                await Snapshot(web ? "browser-chrome" : "application-custom", picker);
                picker.Close();
            }
            await Interactive(false);
            await IdentityUITests.Check(manager, key, Snapshot, log);
            if (scale != 100)
            {
                manager.ClientSize = Ui.Size(788, 466);
                await Snapshot("compact-home");
                await Note();
                await Snapshot("compact-end");
                return;
            }
            UsageSample.Snapshot(log, null);
            await UsageSample.Idle(log);
            await Note();
            await Files();
            await Reader();
            await Window();
            manager.Navigate(2);
            await Snapshot("09-history");
            foreach (var kind in new[] { SpaceKind.Note, SpaceKind.Files, SpaceKind.Reader })
                using (var sheet = new TaskDialog(kind, null, () => false))
                {
                    sheet.Show(manager);
                    await Snapshot("setup-" + kind, sheet);
                    sheet.Close();
                }
            using (var help = new HelpDialog())
            {
                help.Show(manager);
                await Snapshot("help", help);
                help.Close();
            }
            string file = Path.Combine(folder, "new.txt");
            Saving.WriteNew(file, "txt", Encoding.UTF8.GetBytes("first"));
            bool denied = false;
            try { Saving.WriteNew(file, "txt", new byte[2]); } catch (IOException) { denied = true; }
            Require(denied && File.ReadAllText(file) == "first", "Overwrote a saved file");
            manager.Navigate(0);
            manager.ClientSize = Ui.Size(788, 466);
            await Snapshot("compact-home");
            log.WriteLine("PASS: dialog rendering, compact bounds, no overwrites");
        }

        internal static int Run(string id, int dpi, TextWriter output, bool agent, bool lab)
        {
            key = id;
            scale = dpi;
            log = output;
            folder = PrivateDesktop.Output(id);
            DesktopNative.VerifyDesktop(PrivateDesktop.Name(key));
            Ui.Start(dpi / 100f);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            int result = 1;
            using (owner = new Coordinator())
            using (var server = new AccessServer(owner))
            using (manager = new ManagerForm(owner, server))
            {
                manager.Shown += async delegate
                {
                    try
                    {
                        if (lab) await Lab();
                        else if (agent)
                        {
                            await ExplicitRoutes();
                            await StartAndExtend();
                            await ChatFirst();
                            if (File.Exists(FirefoxTransport.Installed)) await Combined();
                            await ApplicationBoard();
                            await AgentNote();
                            await Files(true);
                            await Reader(true);
                            try { if (File.Exists(FirefoxTransport.Installed)) await Interactive(true); }
                            catch (LiveFailure e) { if (e.Code != "missing") throw; log.WriteLine("SKIP Firefox absent"); }
                        }
                        else await Check();
                        result = 0;
                    }
                    catch (Exception ex) { log.WriteLine(ex); }
                    finally { manager.Close(); }
                };
                Application.Run(manager);
            }
            Ui.Release();
            return result;
        }
    }
}
