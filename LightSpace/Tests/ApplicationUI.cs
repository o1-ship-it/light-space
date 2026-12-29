using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal static partial class UITests
    {
        // All invocations are of local form handlers on our test desktop.
        // Neither physical input nor a global input queue is used.
        private static async Task AppSheet<T>(string command, Func<T,Task> inspect) where T : Form
        {
            var done=new TaskCompletionSource<bool>();
            using(var timer=new Timer{ Interval=65 })
            {
                timer.Tick+=async delegate
                {
                    var sheet=Application.OpenForms.OfType<T>().SingleOrDefault(f=>f.Visible && f.Owner==manager);
                    if (sheet==null) return;
                    timer.Stop();
                    try
                    {
                        DesktopNative.VerifyDesktop(PrivateDesktop.Name(key));
                        await inspect(sheet);
                        done.SetResult(true);
                    }
                    catch(Exception e){ sheet.Close(); done.SetException(e); }
                };
                timer.Start();
                Act(command);
                if (await Task.WhenAny(done.Task,Task.Delay(12000))!=done.Task) throw new Exception("No dialog for "+command);
                await done.Task;
            }
        }

        private static async Task ExplicitRoutes()
        {
            manager.ClientSize=scale==100 ? Ui.Size(1036,688) : Ui.Size(788,466);
            manager.Navigate(0);
            foreach(bool approve in new[]{false,true})
            using(var client=new Client())
            {
                var request=new{mode="application",execution_mode="current_user",app_name="便笺排版实验",
                    permissions=new[]{"read"},prepare=true,require_agent=false,duration_minutes=3,purpose="试验同账户申请"};
                var pending=await Task.Run(()=>client.Tool("request_access",request));
                manager.Sync();
                var consent=Children(manager).OfType<CheckBox>().Single(c=>c.Visible && c.Text=="本次用我的账户");
                var start=Children(manager).OfType<ActionButton>().Single(b=>b.Visible && b.Text=="批准同账户启动");
                Require(!start.Enabled && !consent.Checked && Equals(pending["executionMode"],"current_user"),"Current identity implicitly accepted");
                if(!approve) await Snapshot("55-compatibility");
                consent.Checked=true;
                Require(start.Enabled && owner.State().Space==null,"Launched before click");
                if(!approve)
                {
                    Act("拒绝");
                    Require(owner.State().Space==null && owner.State().Code==null,"Decline leaked task");
                    continue;
                }
                var wait=Task.Run(()=>client.Tool("get_workspace_status",new{mode="application",wait_seconds=15}));
                Act("批准同账户启动");
                var result=await wait;
                Require(Equals(result["state"],"connected") && Equals(result["executionIdentity"],"current_user") &&
                    Equals(result["executionMode"],"current_user") && !owner.State().Space.IsAgent,"Wrong local grant");
                client.Tool("revoke_permission",new{workspace_id=owner.State().Space.Id,permission="all"});
                await Stop();
            }
            manager.Navigate(0);
            using(var client=new Client())
            {
                var req=new{mode="browser",execution_mode="current_user",require_agent=false,
                    permissions=new[]{"read"},prepare=true,duration_minutes=3,purpose="测试浏览器选择"};
                await Task.Run(()=>client.Tool("request_access",req));
                manager.Sync();
                await AppSheet<LiveDialog>("选择浏览器",async sheet=>{
                    var pick=Children(sheet).OfType<ComboBox>().Single(c=>c.AccessibleName=="浏览器与运行身份");
                    var start=Children(sheet).OfType<ActionButton>().Single(b=>b.Text=="启动任务" || b.Text=="批准并启动");
                    Require(pick.SelectedIndex==0 && !start.Enabled && sheet.AcceptButton==null,"Automatic browser choice");
                    await Snapshot("56-compat-browser",sheet);
                    var port=Children(sheet).OfType<TextBox>().Single(c=>c.AccessibleName=="本次本机 HTTP 代理端口");
                    var pages=Children(sheet).OfType<TextBox>().Single(c=>c.AccessibleName=="本次允许的站点");
                    var useProxy=Children(sheet).OfType<CheckBox>().Single(c=>c.Text.Contains("本机 HTTP 代理"));
                    pick.SelectedIndex=2;
                    pages.Text="https://example.org/";
                    Require(!useProxy.Checked && !port.Enabled,"Proxy silently selected");
                    useProxy.Checked=true;
                    Require(port.Visible && port.Enabled,"Missing proxy port");
                    port.Text="7890";
                    await Snapshot("58-task-proxy",sheet);
                    pages.Text="https://example.net/";
                    Require(!useProxy.Checked && !port.Enabled && port.Text=="","Proxy selection survived changed site");
                    sheet.Close();
                });
                // Invalid HTTP is rejected locally, before a browser or network request.
                // A failed launch must remain visible while the request is still pending.
                var pendingCode=owner.State().Code;
                await manager.BeginTask(new Options { Kind=SpaceKind.Browser,UseAgent=false,
                    Engine="edge",Pages=new[]{"http://example.invalid/"},Minutes=3 });
                manager.Sync();
                Require(owner.State().Space==null && pendingCode!=null && owner.State().Code==pendingCode &&
                    Children(manager).OfType<Label>().Any(c=>c.Visible && c.ForeColor==Ui.Red &&
                        c.Text.Contains("公开的 HTTPS")),"Startup error hidden by pending setup");
                await Snapshot("57-browser-error");
                Act("拒绝");
            }
            using(var client=new Client())
            {
                var req=new{mode="browser",execution_mode="current_user",require_agent=false,
                    browser_engine="edge",start_url="https://example.org/",permissions=new[]{"read","interact","view"},
                    prepare=true,one_frame=true,duration_minutes=3,purpose="核对浏览器快捷授权"};
                var pending=await Task.Run(()=>client.Tool("request_access",req));
                manager.Sync();
                var launch=Children(manager).OfType<ActionButton>().Single(b=>b.Visible && b.Text.StartsWith("批准 Edge"));
                var site=Children(manager).OfType<TextBox>().Single(c=>c.Visible && c.AccessibleName=="核对本次启动目标");
                Require(launch.Enabled && site.ReadOnly && site.Text.Contains(req.start_url) &&
                    site.Text.Contains("Edge") && owner.State().Space==null && Equals(pending["browser_engine"],"edge"),
                    "Unsafe quick browser launch");
                await Snapshot("59-browser-launch");
                Act("拒绝");
                Require(owner.State().Code==null && owner.State().Space==null,"Decline leaked a browser");
            }
            log.WriteLine("PASS opt-in reset, browser selection, explicit site preview, refusal without launch");
        }

        private static async Task StartAndExtend()
        {
            manager.ClientSize = scale==100 ? Ui.Size(1036,688) : Ui.Size(788,466);
            manager.Navigate(0);
            var library=new AppLibrary(System.IO.Path.Combine(folder,"library-test"));
            using(var sheet=new AppLibraryDialog("编辑器测试",library))
            {
                DesktopNative.VerifyDesktop(PrivateDesktop.Name(key));
                sheet.Show(manager);
                await sheet.SelectImage(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"FixtureEditor.exe"));
                var add=Children(sheet).OfType<ActionButton>().Single(b=>b.Text=="保存到应用库");
                Require(add.Enabled,"Library could not inspect executable");
                await Snapshot("54-library",sheet);
                add.PerformClick();
                Require(sheet.DialogResult==DialogResult.OK,"Library entry failed");
                sheet.Close();
            }
            var saved=library.Lookup("编辑器测试");
            Require(saved!=null && saved.Digest.Length==64 && !saved.Messages,"Bad persisted app");
            library.Remove("编辑器测试");
            Require(library.Lookup("编辑器测试")==null,"Library removal failed");
            using(var client=new Client())
            {
                var request=new{mode="application",purpose="核对排版实验中的便笺",app_name="便笺排版实验",
                    permissions=new[]{"read"},prepare=true,require_agent=true,duration_minutes=3};
                var ask=await Task.Run(()=>client.Tool("request_access",request));
                manager.Sync();
                Require(owner.State().Space==null && owner.State().Code==(string)ask["code"],"Started without approval");
                await Snapshot("52-launch");
                var wait=Task.Run(()=>client.Tool("get_workspace_status",new{mode="application",wait_seconds=10}));
                await Task.Delay(280);
                Require(!wait.IsCompleted,"Should wait for user");
                Act("批准并启动");
                var state=await wait;
                Require(Equals(state["state"],"connected") && Equals(state["executionIdentity"],"light_space_agent") &&
                    owner.State().Approved && owner.State().Rights==Rights.Read,"Approval wait lost task");
                var t=owner.State().Space;
                var change=new{workspace_id=t.Id, mode="application",purpose="填写便笺并生成预览",duration_minutes=5,
                    permissions=new[]{"read","interact"},require_agent=true};
                var pending=client.Tool("request_access",change);
                Require(!Equals(pending["code"],ask["code"]) && owner.State().Changing,"No new approval");
                manager.Navigate(1);
                await Snapshot("53-more");
                Act("拒绝新增");
                Require(owner.State().Approved && owner.State().Rights==Rights.Read &&
                    Equals(client.Tool("get_workspace_status",new{mode="application"})["change"],"declined"),"Decline lost original grant");
                client.Tool("request_access",change);
                manager.Sync();
                Act("批准变更");
                var final=client.Tool("get_workspace_status",new{mode="application"});
                Require(owner.State().Space==t && owner.State().Rights==(Rights.Read|Rights.Interact) &&
                    (int)final["expiresIn"]<=(int)state["expiresIn"] && Equals(final["change"],"approved"),"Bad final grant");
                client.Tool("revoke_permission",new{workspace_id=t.Id,permission="all"});
                manager.Navigate(0);
                await Stop();
                log.WriteLine("PASS named launch and consent UI: library add/remove, idle until allowed, waited, rejected then approved change, same task, no extension");
            }
        }

        private static async Task ChatFirst()
        {
            manager.ClientSize = scale==100 ? Ui.Size(1036,688) : Ui.Size(788,466);
            manager.Navigate(0);
            using (var probe=new Client())
            {
                var setup=await Task.Run(()=>probe.Tool("request_access",new {mode="application",purpose="只在工作台上试用指针、按键和菜单",
                    permissions=new[]{"read","view","interact","pointer","keyboard","menu"},one_frame=false,
                    require_agent=true,duration_minutes=3,prepare=true}));
                Require(Equals(setup["needs_setup"],true) && owner.State().Space==null,"No app setup");
                manager.Sync();
                await AppSheet<LiveDialog>("选择应用",async sheet=>
                {
                    var parts=Children(sheet).ToArray();
                    var canvas=parts.OfType<CheckBox>().Single(c=>c.Text.Contains("允许画面"));
                    var agent=parts.OfType<CheckBox>().Single(c=>c.Text.Contains("LightSpaceAgent"));
                    var start=parts.OfType<ActionButton>().Single(c=>c.Text=="启动任务");
                    var pick=parts.OfType<ComboBox>().Single(c=>c.AccessibleName=="选择程序");
                    Require(!canvas.Checked && !start.Enabled && parts.OfType<Label>().Any(l=>l.Visible && l.Text.Contains("申请含指针")),
                        "Silent pointer grant, missing hint, or launch allowed without canvas");
                    await Snapshot("50-app-setup",sheet);
                    canvas.Checked=true;
                    Require(start.Enabled,"Explicit canvas opt-in rejected");
                    agent.Checked=false;
                    canvas.Checked=true;
                    Require(!start.Enabled,"Agent request switched identity");
                    agent.Checked=true;
                    pick.SelectedIndex=2;
                    Require(!start.Enabled && !canvas.Checked && !canvas.Enabled,"Read-only app cannot satisfy pointer requests");
                    sheet.Close();
                });
                Act("拒绝");
                await Until(()=>owner.State().Code==null && owner.State().Space==null,"Rejected application setup survived");
            }
            using (var client=new Client())
            {
                var request=new {mode="application",purpose="核对便笺排版内容",permissions=new[]{"read"},require_agent=true,
                    duration_minutes=3,prepare=true};
                var pending=await Task.Run(()=>client.Tool("request_access",request));
                var other=await Task.Run(()=>client.Tool("request_access",new {mode="browser",purpose="查找杭州书目",
                    permissions=new[]{"read","interact"},duration_minutes=3,require_agent=true,prepare=true}));
                Require(Equals(pending["needs_setup"],true) && !pending.ContainsKey("workspace_id") &&
                    Equals(other["needs_setup"],true) && !other.ContainsKey("workspace_id") &&
                    !Equals(pending["code"],other["code"]) && owner.State().Space==null, "Setup granted access");
                Denied(client.Raw("inspect_controls",new{workspace_id="pending",offset=0}),"awaiting_approval");
                manager.Sync();
                await Snapshot("45-chat-request");
                Act("浏览器待授权");
                Require(manager.Controller.State().Space==null && Field<Label>((string)other["code"]).Visible,
                    "Browser started without selection");
                await AppSheet<LiveDialog>("选择浏览器",sheet=>
                {
                    var parts=Children(sheet).ToArray();
                    var pick=parts.OfType<ComboBox>().Single(c=>c.AccessibleName=="浏览器与运行身份");
                    var start=parts.OfType<ActionButton>().Single(c=>c.Text=="启动任务");
                    pick.SelectedIndex=1;
                    Require(!start.Enabled,"Chrome allowed for independent request");
                    pick.SelectedIndex=2;
                    Require(!start.Enabled,"Edge allowed for independent request");
                    pick.SelectedIndex=0;
                    Require(start.Enabled,"Firefox not offered");
                    sheet.Close();
                    return Task.FromResult(true);
                });
                Act("拒绝");
                await Until(()=>manager.Controller==owner && owner.State().Code!=null,"Pending request not restored");
                await Until(()=>Equals(client.Tool("get_workspace_status",new {mode="browser"})["state"],"disconnected"),
                    "Rejected setup retained");
                Require(Field<Label>((string)pending["code"]).Visible,"Lost pending request");
                await AppSheet<LiveDialog>("选择应用",sheet=>
                {
                    var controls=Children(sheet).ToArray();
                    controls.OfType<ComboBox>().Single(c=>c.AccessibleName=="选择程序").SelectedIndex=4;
                    controls.OfType<ActionButton>().Single(c=>c.Text=="启动任务").PerformClick();
                    return Task.FromResult(true);
                });
                await Until(()=>owner.State().Space!=null && !owner.State().Starting &&
                    Children(manager).OfType<ActionButton>().Any(x=>x.Text=="批准授权" && x.Visible && x.Enabled),"No final review");
                Require(!owner.State().Approved && owner.State().Space.IsAgent && owner.State().Code==(string)pending["code"],
                    "Wrong identity, approval or changed code");
                Denied(client.Raw("inspect_controls",new {workspace_id="pending",offset=0}),"awaiting_approval");
                Act("批准授权");
                var status=client.Tool("get_workspace_status",new{mode="application"});
                string id=(string)status["workspace_id"];
                Require(Equals(status["executionIdentity"],"light_space_agent") && owner.State().Rights==Rights.Read &&
                    Wire.Encode(client.Tool("inspect_controls",new{workspace_id=id,offset=0})).Contains("便笺内容"),
                    "Missing intended controls");
                Denied(client.Raw("capture_workspace",new{workspace_id=id}),"not_granted");
                client.Tool("revoke_permission",new{workspace_id=id,permission="all"});
                manager.Navigate(0);
                await Stop();
                log.WriteLine("PASS chat-first: two setup requests, no auto-start, deny one, verified owner choice, separate approval, read-only access and cleanup");
            }
        }

        private static async Task Combined()
        {
            manager.ClientSize = scale==100 ? Ui.Size(1036,688) : Ui.Size(788,466);
            manager.Navigate(0);
            await Snapshot("40-combined-home");
            int step=0;
            using (var timer = new Timer{ Interval=80 })
            {
                timer.Tick += delegate
                {
                    var sheet = Application.OpenForms.OfType<LiveDialog>().SingleOrDefault(x=>x.Visible && x.Owner==manager);
                    if (sheet==null) return;
                    DesktopNative.VerifyDesktop(PrivateDesktop.Name(key));
                    var controls=Children(sheet).ToArray();
                    if (step==1)
                    {
                        timer.Stop();
                        controls.OfType<ComboBox>().Single(x=>x.AccessibleName=="选择程序").SelectedIndex=4;
                    }
                    var run=controls.OfType<ActionButton>().Single(x=>x.Text==(step==0?"下一步":"启动两项"));
                    Require(run.Enabled,"Pair startup unavailable");
                    step++;
                    run.PerformClick();
                };
                timer.Start();
                Act("浏览器＋应用");
            }
            await Until(()=>manager.Paired && manager.Controller.State().Space!=null &&
                manager.Controller.State().Space.LastFrame!=null && Field<ActionButton>("切到浏览器").Enabled,
                "No paired application",65000);
            var apps=manager.Controller;
            var browser=owner.State().Space;
            var app=apps.State().Space;
            Require(browser.IsAgent && browser.Engine=="firefox" && app.AgentApp && app.IsAgent && app.Id!=browser.Id,
                "Separate identities or task IDs missing");
            await Snapshot("41-combined-app");
            using(var client=new Client())
            {
                var req=await Task.Run(()=>client.Tool("request_access",new{mode="browser",purpose="查找杭州书目",
                    permissions=new[]{"read","interact"},duration_minutes=2,require_agent=true}));
                manager.Sync();
                Act("浏览器待授权");
                Require(manager.Controller==owner && Field<Label>((string)req["code"]).Visible,"Wrong browser grant");
                Act("批准授权");
                var a=await Task.Run(()=>client.Tool("request_access",new{mode="application",purpose="将书名填入排版实验",
                    permissions=new[]{"read","interact"},duration_minutes=2,require_agent=true}));
                Require(!apps.State().Approved && owner.State().Approved && !Equals(req["code"],a["code"]),"Leaked grant");
                var book=await Task.Run(()=>client.Tool("get_workspace_status",new{mode="browser"}));
                var b=new {workspace_id=(string)book["workspace_id"]};
                Require(b.workspace_id==browser.Id,"Browser status");
                var list=(object[])client.Tool("list_workspaces",new{})["workspaces"];
                Require(list.Length==1 && !((Map)client.Tool("get_workspace_status",new{mode="application"})).ContainsKey("workspace_id"),
                    "Pending application visible");
                manager.Sync();
                Act("应用待授权");
                Require(Field<Label>((string)a["code"]).Visible,"Wrong app grant");
                await Snapshot("42-combined-approval");
                Act("批准授权");
                var second=client.Tool("get_workspace_status",new{mode="application"});
                Require(Equals(second["workspace_id"],app.Id) && Equals(second["executionIdentity"],"light_space_agent"),"App status");
                var task=new {workspace_id=app.Id};
                Require(((object[])client.Tool("list_workspaces",new{})["workspaces"]).Length==2,"Both grants expected");
                manager.Navigate(0);
                await Task.Run(delegate
                {
                    Denied(client.Raw("capture_workspace",task),"not_granted");
                    Denied(client.Raw("capture_workspace",b),"not_granted");
                    Denied(client.Raw("inspect_controls",new{workspace_id=Guid.NewGuid().ToString("N"),offset=0}),"expired_id");
                    Require(Wire.Encode(client.Tool("inspect_controls",new{workspace_id=browser.Id,offset=0})).Contains("城市书架"),"Wrong browser");
                    Require(Wire.Encode(client.Tool("inspect_controls",new{workspace_id=app.Id,offset=0})).Contains("便笺内容"),"Wrong app");
                });
                var webId = new { workspace_id=browser.Id,offset=0 };
                var docId = new { workspace_id=app.Id,offset=0 };
                var original = app.LastFrame;
                await Task.Run(delegate
                {
                    Func<object,string,string> control=(target,name)=>
                        (string)((object[])client.Tool("inspect_controls",target)["controls"]).Cast<Map>()
                            .Single(x=>Equals(x["name"],name))["control_id"];
                    client.Tool("set_control_text",new{workspace_id=browser.Id,control_id=control(webId,"城市或书名"),value="杭州"});
                    client.Tool("invoke_control",new{workspace_id=browser.Id,control_id=control(webId,"查找")});
                    var result=(string)client.Tool("inspect_controls",webId)["text"];
                    var title=result.Split('\n').Select(x=>x.Trim()).Single(x=>x=="西湖边的手记");
                    Require(result.Contains("「杭州」的结果 · 1 本"),"Unverified lookup");
                    client.Tool("set_control_text",new{workspace_id=app.Id,control_id=control(docId,"便笺内容"),value=title});
                    client.Tool("invoke_control",new{workspace_id=app.Id,control_id=control(docId,"生成预览")});
                    Require(((string)client.Tool("inspect_controls",docId)["text"]).Contains("「"+title+"」"),"Missing title in application");
                });
                await Until(()=>app.LastFrame!=null && app.LastFrame!=original && !apps.State().Busy &&
                    Field<ActionButton>("切到浏览器").Enabled,"No updated application preview");
                await Snapshot("44-combined-result");
                manager.TogglePause();
                Denied(client.Raw("inspect_controls",new{workspace_id=app.Id,offset=0}),"paused");
                Require(!owner.State().Paused && !Wire.Encode(client.Tool("inspect_controls",
                    new{workspace_id=browser.Id,offset=0})).Contains("便笺内容"),"Browser paused with app");
                manager.TogglePause();
                await Until(()=>Field<ActionButton>("切到浏览器").Enabled,"Cannot switch to browser");
                Act("切到浏览器");
                await Until(PreviewReady,"Browser not resumed");
                await Snapshot("43-combined-browser");
                client.Tool("revoke_permission",new{workspace_id=app.Id,permission="all"});
                Require(!apps.State().Approved && owner.State().Approved && app.Valid,"Revoking app stopped a task");
                Require(((object[])client.Tool("list_workspaces",new{})["workspaces"]).Length==1,"Remaining browser hidden");
                Act("停止当前");
                await Until(()=>manager.Controller==apps && owner.State().Space==null && !owner.State().Stopping &&
                    !manager.Paired && Field<ActionButton>("立即停止").Enabled,"Stopping browser lost app");
                Require(app.Valid && apps.State().Space==app,"Remaining application replaced");
            }
            Act("立即停止");
            await Until(()=>!apps.State().Stopping && apps.State().Space==null && manager.Controller==owner &&
                Field<ActionButton>("快速体验").Enabled,"Pair cleanup");
            Require(!owner.State().CleanupFailed && !apps.State().CleanupFailed,"Pair cleanup incomplete");
            log.WriteLine("PASS combined UI: two independent tasks, separate codes, grants, previews, switch, pause, revoke, stop and cleanup");
        }

        private static async Task ApplicationBoard()
        {
            manager.ClientSize=scale==100 ? Ui.Size(1036,688) : Ui.Size(788,466);
            manager.Navigate(0);
            await AppSheet<LiveDialog>("后台应用",async sheet=>
            {
                var controls=Children(sheet).ToArray();
                Require(controls.OfType<CheckBox>().Single(c=>c.Text.Contains("LightSpaceAgent")).Checked,"Independent app not default");
                var enable=controls.OfType<CheckBox>().Single(c=>c.Text.Contains("允许画面"));
                Require(!enable.Checked,"Implicit canvas grant");
                var picker=controls.OfType<ComboBox>().Single(c=>c.AccessibleName=="选择程序");
                var accept=controls.OfType<ActionButton>().Single(c=>c.Text=="启动任务");
                var messages=controls.OfType<CheckBox>().Single(c=>c.Text.Contains("消息兼容"));
                var host=controls.OfType<CheckBox>().Single(c=>c.Text.Contains(".NET Framework"));
                var trust=controls.OfType<CheckBox>().Single(c=>c.Text.Contains("我信任"));
                picker.SelectedIndex=3;
                string folder=AppDomain.CurrentDomain.BaseDirectory;
                Require(!accept.Enabled && !trust.Enabled && !host.Enabled,"Allowed unchecked image");
                await sheet.ChooseImage(System.IO.Path.Combine(folder,"FixtureWpf.exe"));
                Require(!accept.Enabled && trust.Enabled && host.Enabled,"Missing executable preflight");
                trust.Checked=true;
                Require(accept.Enabled,"Compatible image cannot be selected");
                host.Checked=true;
                Require(!trust.Checked && !accept.Enabled && !messages.Enabled,"Changed drawing mode retained trust");
                host.Checked=false;
                trust.Checked=true;
                messages.Checked=true;
                Require(!trust.Checked && !host.Enabled && !accept.Enabled,"Changed desktop retained trust");
                enable.Checked=trust.Checked=true;
                await sheet.ChooseImage(System.IO.Path.Combine(folder,"FixtureAdmin.exe"));
                Require(!accept.Enabled && !trust.Enabled && !host.Enabled && !enable.Enabled &&
                    !trust.Checked && !host.Checked && !enable.Checked && !messages.Checked && !messages.Enabled &&
                    controls.OfType<Label>().Any(c=>c.Visible && c.Text.Contains("管理员权限")),"Elevation not blocked");
                await Snapshot("38-app-preflight",sheet);
                picker.SelectedIndex=0;
                enable.Checked=true;
                await Snapshot("31-app-picker",sheet);
                controls.OfType<ActionButton>().Single(c=>c.Text=="启动任务").PerformClick();
            });
            await Until(PreviewReady,"No independent drawing preview",34000);
            var app=owner.State().Space;
            Require(app.AgentApp && app.DrawForms && app.LastFrame.Width==844,"Wrong task or pixels");
            await Snapshot("32-app-board");
            await AppSheet<AppCheckDialog>("兼容检查",async sheet=>
            {
                var fields=Children(sheet).OfType<Label>().Where(c=>c.Visible).Select(c=>c.Text).ToArray();
                Require(fields.Any(t=>t.Contains("可调用 3 项")) && fields.Any(t=>t.Contains("844 × 526")) &&
                    fields.Any(t=>t.Contains("LightSpaceAgent")) && fields.Any(t=>t.Contains("未执行任何动作")) &&
                    fields.Any(t=>t.Contains("有位置示意")) && fields.Contains("后台按键") && fields.Contains("菜单命令") &&
                    app.Revision==0,"Compatibility report changed content or has wrong evidence");
                await Snapshot("39-app-check",sheet);
                Children(sheet).OfType<ActionButton>().Single(c=>c.Text=="返回工作台").PerformClick();
            });
            await Until(PreviewReady,"Check did not return to current app");
            using (var client=new Client())
            {
                var ask=await Task.Run(()=>client.Tool("request_access",new {mode="application",purpose="试拖节点 A，核对同名窗口并编辑名称",
                    permissions=new[]{"read","view","interact","pointer","keyboard","menu"},duration_minutes=3,require_agent=true,one_frame=false}));
                manager.Sync();
                Act("核对并授权");
                var menu=Field<CheckBox>("菜单命令");
                Require(menu.Checked && menu.Enabled,"Missing menu approval");
                var keyboard=Field<CheckBox>("后台按键");
                Require(keyboard.Checked && keyboard.Enabled,"Keys not presented for approval");
                var pointer=Field<CheckBox>("指针操作");
                var single=Field<CheckBox>("仅限一张");
                var read=Field<CheckBox>("读窗口和控件");
                var interact=Field<CheckBox>("填写和调用控件");
                Require(pointer.Checked && pointer.Enabled && read.Checked && !single.Checked &&
                    Field<Label>((string)ask["code"]).Visible,"Wrong app scope");
                await Snapshot("33-app-approval");
                single.Checked=true; manager.Sync();
                Require(!pointer.Checked && !pointer.Enabled,"Single-frame canvas still permitted");
                single.Checked=false; manager.Sync();
                pointer.Checked=true;
                read.Checked=false; manager.Sync();
                Require(!pointer.Checked && !interact.Checked && !pointer.Enabled && !keyboard.Checked && !keyboard.Enabled && !menu.Checked && !menu.Enabled,"Read-dependent rights remained");
                read.Checked=true; manager.Sync(); interact.Checked=true; manager.Sync(); pointer.Checked=true;
                Require(keyboard.Enabled && !keyboard.Checked,"Keys regranted implicitly");
                keyboard.Checked=menu.Checked=true;
                Act("批准授权");
                Require(owner.State().Rights==(Rights.Read|Rights.Interact|Rights.Pointer|Rights.View|Rights.Keyboard|Rights.Menu),"Wrong app grant");
                manager.Navigate(0);
                var first=app.LastFrame;
                await AppSheet<PointDialog>("画面操作",async sheet=>
                {
                    Require(owner.State().Paused,"Local takeover should pause the assistant");
                    var view=Children(sheet).OfType<PointPreview>().Single();
                    var send=Children(sheet).OfType<ActionButton>().Single(c=>c.Text=="执行一次");
                    Require(!send.Enabled,"Action enabled before selection");
                    var start=view.PreviewPoint(new Point(161,276));
                    view.Begin(start); view.Finish(new Point(0,0));
                    Require(!view.Ready && !send.Enabled,"Letterbox became a gesture");
                    view.Begin(start); view.Finish(view.PreviewPoint(new Point(275,310)));
                    Require(send.Enabled && sheet.Gesture=="drag" && Math.Abs(sheet.From.X-161)<=1 &&
                        Math.Abs(sheet.From.Y-276)<=1 && Math.Abs(sheet.To.X-275)<=1,"Image coordinate transform");
                    var mode=Children(sheet).OfType<ComboBox>().Single();
                    mode.SelectedIndex=2;
                    Require(!send.Enabled,"Right click accepted a drag");
                    mode.SelectedIndex=0;
                    await Snapshot("34-app-point",sheet);
                    send.PerformClick();
                });
                await Until(()=>app.Revision>0 && PreviewReady(),"No new gesture preview");
                Require(!app.LastFrame.Png.SequenceEqual(first.Png) && ((string)app.Inspect(0)["text"]).Contains("节点 A"),"Point did not move node");
                await Snapshot("35-app-moved");
                manager.Navigate(1);
                Act("撤销连接");
                manager.Navigate(0);
            }
            foreach(string name in new[]{"打开详情 A","打开详情 B"})
            {
                var revision=app.Revision;
                await ControlAction(name,null);
                await Until(()=>app.Revision>revision && PreviewReady(),"Cannot open child");
            }
            await Until(()=>!owner.State().Busy && app.AppWindows().Length==3,"Companion did not launch");
            int before=app.Revision;
            await AppSheet<AppWindowDialog>("切换窗口",async sheet=>
            {
                var list=Children(sheet).OfType<ListBox>().Single();
                var details=Enumerable.Range(0,list.Items.Count).Where(i=>list.Items[i].ToString().Contains("轻境 · 详情")).ToArray();
                Require(details.Length==2 && !Equals(list.Items[details[0]],list.Items[details[1]]),"Ambiguous same title");
                list.SelectedIndex=details[0];
                await Snapshot("36-app-windows",sheet);
                Children(sheet).OfType<ActionButton>().Single(c=>c.Text=="切换窗口").PerformClick();
            });
            await Until(()=>app.Revision>before && PreviewReady(),"No dialog preview");
            Require(app.LastFrame.Width==520,"Wrong dialog pixels");
            await Snapshot("37-app-detail");
            int mapBefore=app.Revision;
            await AppSheet<ControlDialog>("操作控件",async sheet=>
            {
                var map=Children(sheet).OfType<ControlMap>().Single();
                var list=Children(sheet).OfType<ListBox>().Single();
                int i=Enumerable.Range(0,list.Items.Count).Single(n=>list.Items[n].ToString().Contains("确认名称"));
                var box=map.RegionFor(i);
                Require(box.Width>0 && box.Height>0,"Control map omitted item");
                map.Pick(new Point(box.Left+box.Width/2,box.Top+box.Height/2));
                Require(list.SelectedIndex==i && app.Revision==mapBefore,"Control map activated application");
                await Snapshot("51-app-layout",sheet);
                sheet.Close();
            });
            await Until(()=>PreviewReady() && app.Revision==mapBefore,"Diagram changed app");
            before=app.Revision;
            await AppSheet<OverviewDialog>("窗口总览",async sheet=>
            {
                var combo=Children(sheet).OfType<ComboBox>().Single();
                var canvas=Children(sheet).OfType<Canvas>().Single();
                Require(combo.Items.Count==3 && combo.Items.Cast<string>().Count(v=>v.Contains("子进程"))==1,"Invalid overview");
                var area=canvas.ImageBounds();
                sheet.Pick(new Point(area.X+area.Width/4,area.Y+area.Height/4));
                Require(combo.SelectedIndex==0,"Tile hit testing failed");
                combo.SelectedIndex=Enumerable.Range(0,3).Single(i=>combo.Items[i].ToString().Contains("子进程"));
                await Snapshot("46-app-overview",sheet);
                Children(sheet).OfType<ActionButton>().Single(b=>b.Text=="切换窗口").PerformClick();
            });
            await Until(()=>app.Revision>before && PreviewReady(),"Overview selection failed");
            Require(((string)app.Inspect(0)["text"]).Contains("卡片 B"),"Did not select child process in overview");
            foreach(bool replacing in new[]{false,true})
            {
                before=app.Revision;
                await AppSheet<KeyDialog>("按键",async sheet=>
                {
                    var children=Children(sheet).ToArray();
                    var action=children.OfType<ComboBox>().Single(c=>c.AccessibleName=="可用按键");
                    var execute=children.OfType<ActionButton>().Single(b=>b.Text=="执行一次");
                    Require(!execute.Enabled,"Allowed empty text");
                    if(replacing)
                    {
                        children.OfType<TextBox>().Single().Text="杭州书目 · 已核对";
                        await Snapshot("47-app-keys",sheet);
                    }
                    else action.SelectedIndex=Enumerable.Range(0,action.Items.Count)
                        .Single(i=>action.Items[i].ToString().Contains("全选"));
                    Require(execute.Enabled,"Key action still blocked");
                    execute.PerformClick();
                });
                await Until(()=>app.Revision>before && PreviewReady(),"Key operation did not refresh");
            }
            Require(((string)app.Inspect(0)["text"]).Contains("杭州书目 · 已核对"),"Key edit lost");
            before=app.Revision;
            await AppSheet<CommandDialog>("菜单",async sheet=>
            {
                var list=Children(sheet).OfType<ListBox>().Single();
                Require(list.Items.Count==2,"Expected two menu commands");
                list.SelectedIndex=Enumerable.Range(0,2).Single(i=>list.Items[i].ToString().Contains("确认名称"));
                await Snapshot("48-app-menu",sheet);
                Children(sheet).OfType<ActionButton>().Single(b=>b.Text=="执行一次").PerformClick();
            });
            await Until(()=>app.Revision>before && PreviewReady(),"No menu refresh");
            await Until(()=>!owner.State().Busy && ((string)app.Inspect(0)["text"]).Contains("已确认 · 杭州书目"),"Menu result missing");
            await Snapshot("49-app-verified");
            await Stop();
            log.WriteLine("PASS independent application UI, explicit gesture grant, permission dependencies, takeover, scaled drag, two equal-title windows and stop");
        }
    }
}
