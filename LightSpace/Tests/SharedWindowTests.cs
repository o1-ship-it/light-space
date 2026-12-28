using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal static class SharedWindowTests
    {
        [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr process, out int code);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

        private static void Check(bool ok, string context)
        {
            if (!ok) throw new InvalidOperationException("Shared window test: " + context);
        }

        private static Map Call(Coordinator owner, Connection client, string name, object args, string denial = null)
        {
            var value = Wire.Decode(Wire.Encode(owner.Invoke(client, name, Wire.Decode(Wire.Encode(args)))));
            string text = (string)((Map)((object[])value["content"])[0])["text"];
            if (denial != null)
            {
                Check(Equals(Wire.Field(value, "isError"), true) && text.StartsWith(denial + " "), name + " expected " + denial + " got " + text);
                return null;
            }
            Check(!Equals(Wire.Field(value, "isError"), true), name + " " + text);
            return Wire.Decode(text);
        }

        private static string Find(Map map, string action, string name = null)
        {
            var item = ((object[])map["controls"]).Cast<Map>().Single(row => Equals(row["action"], action) &&
                (name == null || Equals(row["name"], name)));
            return (string)item["control_id"];
        }

        private static void Exercise(WindowTarget one, WindowTarget two)
        {
            var options = new Options { Kind = SpaceKind.Window, Target = one };
            using (var observer = new Workspace(options))
                Check(observer.Required("inspect_controls") == Rights.None && observer.Required("invoke_control") == Rights.None &&
                    observer.Available == (Rights.View | Rights.Stop), "view-only default changed");
            options.AllowWindowControls = true;
            using (var owner = new Coordinator())
            {
                var client = new Connection();
                var request = Call(owner, client, "request_access", new { mode = "window", purpose = "读取已有测试窗口",
                    permissions = new[] { "read" }, duration_minutes = 3, require_agent = false, prepare = true });
                string initial = (string)request["code"];
                Check(!request.ContainsKey("workspace_id") && owner.State().Space == null, "exposure before selection");
                Call(owner, client, "inspect_controls", new { workspace_id = "guess", offset = 0 }, "awaiting_approval");
                owner.Start(options, initial);
                var space = owner.State().Space;
                string id = space.Id;
                Check(!space.IsAgent && space.Available == (Rights.Read | Rights.Interact | Rights.View | Rights.Stop), "wrong scope");
                var query = new { workspace_id = id, offset = 0 };
                var rows = Call(owner, client, "inspect_controls", query);
                Check(!Wire.Encode(rows).Contains("MASKED-SYNTHETIC") && ((string)rows["text"]).Contains("sample"), "password exposure");
                var oldEdit = new { workspace_id = id, control_id = Find(rows, "set_text"), value = "未获准" };
                Call(owner, client, "set_control_text", oldEdit, "not_granted");
                var change = new { workspace_id = id, mode = "window", purpose = "向当前窗口写入样例",
                    permissions = new[] { "read", "interact" }, duration_minutes = 3, require_agent = false };
                var pending = Call(owner, client, "request_access", change);
                Check((string)pending["code"] != initial && Equals(pending["change"], "pending"), "fresh consent code");
                Call(owner, client, "inspect_controls", query, "awaiting_approval");
                owner.DeclineChange((string)pending["code"]);
                Call(owner, client, "set_control_text", oldEdit, "not_granted");
                pending = Call(owner, client, "request_access", change);
                Check((string)pending["code"] != initial && owner.State().Space == space, "task changed");
                owner.Authorize(client.Code, Rights.Read | Rights.Interact, false);
                var scope = (Map)Call(owner, client, "list_authorized_resources", new { workspace_id = id })["resources"];
                Check(Equals(scope["sharedWindowControl"], true) && Equals(scope["text"], "shared_window_controls_only"), "shared scope absent");
                Call(owner, client, "set_control_text", oldEdit, "inspect_required");
                Call(owner, client, "list_windows", new { workspace_id = id }, "not_granted");
                rows = Call(owner, client, "inspect_controls", query);
                string old = Find(rows, "set_text");
                rows = Call(owner, client, "inspect_controls", query);
                Call(owner, client, "set_control_text", new { workspace_id = id, control_id = old, value = "过期" }, "stale");
                rows = Call(owner, client, "inspect_controls", query);
                const string replacement = "现有窗口 · 样例二十";
                var write = new { workspace_id = id, control_id = Find(rows, "set_text"), value = replacement };
                Call(owner, client, "set_control_text", write);
                Call(owner, client, "set_control_text", write, "inspect_required");
                rows = Call(owner, client, "inspect_controls", query);
                Check(((string)rows["text"]).Contains(replacement) && !Wire.Encode(rows).Contains("MASKED-SYNTHETIC"), "write/readback");
                string button = Find(rows, "invoke", "生成预览");
                owner.Pause(true);
                owner.Pause(false);
                Call(owner, client, "invoke_control", new { workspace_id = id, control_id = button }, "inspect_required");
                rows = Call(owner, client, "inspect_controls", query);
                Call(owner, client, "invoke_control", new { workspace_id = id, control_id = Find(rows, "invoke", "生成预览") });
                rows = Call(owner, client, "inspect_controls", query);
                Check(((string)rows["text"]).Contains("「" + replacement + "」"), "button command was not handled");
                button = Find(rows, "invoke", "生成预览");
                // Another approved editor changes the same synthetic form.
                // The button ID still exists but now has different effects.
                using (var otherEditor = new Workspace(options))
                {
                    Map second = Wire.Decode(Wire.Encode(otherEditor.Inspect(0)));
                    otherEditor.Act(Find(second, "set_text"), "set_text", "另一个值");
                }
                Call(owner, client, "invoke_control", new { workspace_id = id, control_id = button }, "stale");
                rows = Call(owner, client, "inspect_controls", query);
                Check(((string)rows["text"]).Contains("「" + replacement + "」") &&
                    ((string)rows["text"]).Contains("另一个值"), "stale button submitted other input");
                int checks = 0;
                try { space.Act(Find(rows, "set_text"), "set_text", "不应生效", () => ++checks < 2); throw new Exception("revoked edit delivered"); }
                catch (LiveFailure failure) { Check(failure.Code == "expired" && checks == 2, "late consent check"); }
                rows = Call(owner, client, "inspect_controls", query);
                Check(!Wire.Encode(rows).Contains("不应生效"), "late denial did not stop edit");
                Call(owner, client, "revoke_permission", new { workspace_id = id, permission = "read" });
                Check((owner.State().Rights & (Rights.Read | Rights.Interact)) == 0, "dependent permission survived");
                owner.Stop("结束已有窗口联调");
                Check(one.HasSameOwner() && two.HasSameOwner(), "stopping took ownership of an existing application");
            }
            options.Target = two;
            using (var other = new Workspace(options))
            {
                var text = (string)other.Inspect(0)["text"];
                Check(text.Contains("sample") && text.Contains("等待测试") && !text.Contains("样例二十"), "other window changed");
            }
        }

        private static WindowTarget FindWindow(uint pid)
        {
            WindowTarget found = null;
            Check(SpinWait.SpinUntil(delegate
            {
                try { found = WindowTarget.List((int)pid).FirstOrDefault(w => w.Title == "轻境测试样本"); }
                catch (FrameException error)
                {
                    if (error.Code != FrameError.Unavailable) throw;
                    return false; // Empty test desktop before the first window appears.
                }
                return found != null;
            }, 6000), "test fixture missing");
            return found;
        }

        private static void Upgrade(WindowTarget one, WindowTarget other, bool consume)
        {
            long clock = 100;
            using (var owner = new Coordinator(() => clock))
            {
                var client = new Connection();
                var initial = Call(owner, client, "request_access", new { mode="window", purpose="只看一次",
                    permissions=new[]{"view"}, duration_minutes=5, require_agent=false, prepare=true });
                owner.Start(new Options { Kind=SpaceKind.Window, Target=one, Minutes=5 }, (string)initial["code"]);
                var space = owner.State().Space;
                string id = space.Id;
                string oldWindow = client.WindowId;
                long limit = client.Until;
                var shot = new { workspace_id=id, window_id=oldWindow };
                var query = new { workspace_id=id, offset=0 };
                if (consume)
                {
                    object image = owner.Invoke(client, "capture_window", Wire.Decode(Wire.Encode(shot)));
                    Check(client.Rights == Rights.None, "frame not consumed " + Wire.Encode(image).Substring(0,50));
                }
                Rights old = consume ? Rights.None : Rights.View;
                var read = new { workspace_id=id, mode="window", purpose="读原窗控件", require_agent=false,
                    duration_minutes=5, permissions=consume ? new[]{"read"} : new[]{"view","read"} };
                Call(owner, client, "inspect_controls", query, "not_granted");
                Call(owner, new Connection(), "request_access", read, "expired_id");
                var pending = Call(owner, client, "request_access", read);
                Check(Equals(pending["change"], "pending") && space.Required("inspect_controls")==Rights.None, "early unlock");
                string stale = client.Code;
                owner.DeclineChange(stale);
                Check(client.Rights == old && client.Until == limit, "decline changed grant");
                Call(owner, client, "request_access", read);
                clock += 120001;
                Call(owner, client, "inspect_controls", query, "not_granted");
                Check(client.Rights == old && client.Approved && client.Until == limit, "timeout changed grant");
                Call(owner, client, "request_access", read);
                try { owner.Authorize(stale, old | Rights.Read, true, 5, true); throw new Exception("old code accepted"); }
                catch (InvalidOperationException) {}
                try { owner.Authorize(client.Code, old | Rights.Read, true); throw new Exception("silent upgrade"); }
                catch (InvalidOperationException) {}
                try { owner.Authorize(client.Code, old | Rights.Read | Rights.Interact, true, 5, true); throw new Exception("overgrant"); }
                catch (InvalidOperationException) {}
                Check(space.Required("inspect_controls")==Rights.None, "failed approval mutated availability");
                owner.Authorize(client.Code, old | Rights.Read, true, 5, true);
                if (!consume) Call(owner, client, "capture_window", shot, "expired_id");
                var rows = Call(owner, client, "inspect_controls", query);
                var edit = new { workspace_id=id, control_id=Find(rows,"set_text"), value="旧操作" };
                Call(owner, client, "set_control_text", edit, "not_granted");
                var write = new { workspace_id=id, mode="window", purpose="修改原窗", require_agent=false,
                    duration_minutes=5, permissions=consume ? new[]{"read","interact"} : new[]{"view","read","interact"} };
                Call(owner, client, "request_access", write);
                Call(owner, client, "inspect_controls", query, "awaiting_approval");
                owner.Authorize(client.Code, old | Rights.Read | Rights.Interact, true);
                Check(owner.State().Space == space && client.Until == limit && client.Rights == (old|Rights.Read|Rights.Interact),
                    "scope, task or deadline changed");
                Call(owner, client, "set_control_text", edit, "inspect_required");
                rows = Call(owner, client, "inspect_controls", query);
                string expected = consume ? "单帧已用完" : "单帧未使用";
                Call(owner, client, "set_control_text", new {workspace_id=id, control_id=Find(rows,"set_text"), value=expected});
                Check(((string)Call(owner, client, "inspect_controls", query)["text"]).Contains(expected), "missing change");
                using (var second = new Workspace(new Options{ Kind=SpaceKind.Window, Target=other, AllowWindowControls=true }))
                    Check(!((string)second.Inspect(0)["text"]).Contains(expected), "changed wrong window");
                Call(owner, client, "revoke_permission", new {workspace_id=id,permission="all"});
                Call(owner, client, "request_access", read, "expired_id");
                owner.Stop("结束测试");
                Check(one.HasSameOwner() && other.HasSameOwner(), "external window closed");
            }
        }

        private static void Withdraw(WindowTarget one)
        {
            long time=100;
            using (var owner=new Coordinator(()=>time))
            {
                owner.Start(new Options{Kind=SpaceKind.Window,Target=one,AllowWindowControls=true,Minutes=25});
                string id=owner.State().Space.Id;
                var read=new {mode="window",purpose="只读当前窗",permissions=new[]{"read"},duration_minutes=6,require_agent=false};
                var write=new {mode="window",workspace_id=id,purpose="追加修改",permissions=new[]{"read","interact"},duration_minutes=6,require_agent=false};
                var quit=new {workspace_id=id,permission="all"};
                var inspect=new {workspace_id=id,offset=0};
                Guid previous=Guid.Empty;
                foreach (string path in new[]{"during","decline","timeout","remote"})
                {
                    var client=new Connection();
                    Call(owner,client,"request_access",read);
                    owner.Authorize(client.Code,Rights.Read,false);
                    var local=owner.State();
                    Check(!owner.RevokeConnection(previous) && client.Approved,"old UI disconnected fresh peer");
                    previous=local.LocalId;
                    Call(owner,client,"request_access",write);
                    string changed=client.Code;
                    Check(local.Code!=changed && owner.State().LocalId==previous && !owner.Revoke(local.Code),"binding changed");
                    Call(owner,new Connection(),"revoke_permission",quit,"not_connected");
                    Call(owner,client,"revoke_permission",new {workspace_id="other",permission="all"},"expired_id");
                    Call(owner,client,"revoke_permission",new {workspace_id=id,permission="read"},"awaiting_approval");
                    Check(owner.State().Changing,"wrong client, task or partial request changed grant");
                    if (path=="decline") Check(owner.DeclineChange(changed),"decline");
                    if (path=="timeout") {time+=120001; Call(owner,client,"inspect_controls",inspect);}
                    if (path=="remote") Call(owner,client,"revoke_permission",quit);
                    else Check(owner.RevokeConnection(previous),"local cancellation missed rotated decision");
                    time+=120001;
                    Check(!owner.DeclineChange(changed) && client.Released && client.Rights==Rights.None &&
                        owner.State().Code==null && !owner.CanDeliver(client),"grant restored");
                    Call(owner,client,"inspect_controls",inspect,"no_task");
                    try {owner.Authorize(changed,Rights.Read|Rights.Interact,false);throw new Exception("stale approval");}
                    catch(InvalidOperationException){}
                }
                owner.Stop("结束撤权验证");
            }
        }

        private static void ThroughMcp(WindowTarget window)
        {
            using(var owner=new Coordinator())
            using(var server=new AccessServer(owner))
            using(var client=new Client())
            {
                var pending=client.Tool("request_access",new {mode="window",purpose="修改现有表单",prepare=true,
                    require_agent=false,duration_minutes=2,permissions=new[]{"read","interact"}});
                string code=(string)pending["code"];
                Check(owner.State().Space==null && !owner.State().Approved,"app already exposed");
                var options=new Options{Kind=SpaceKind.Window,Target=window,AllowWindowControls=true,Minutes=2};
                bool rejected=false;
                try {owner.Start(options,"00000000"+code);} catch(InvalidOperationException){rejected=true;}
                Check(rejected && !owner.State().Approved && owner.State().Space==null,"stale approval");
                owner.Start(options,code);
                var state=client.Tool("get_workspace_status",new{mode="window",wait_seconds=1});
                Check(Equals(state["executionIdentity"],"current_user"),"shared window identity");
                string id=(string)state["workspace_id"];
                var inspect=new{workspace_id=id,offset=0};
                var first=client.Tool("inspect_controls",inspect);
                Check(!Wire.Encode(first).Contains("MASKED-SYNTHETIC"),"masked control via MCP");
                string text="共享窗口联调成功";
                client.Tool("set_control_text",new{workspace_id=id,control_id=Find(first,"set_text"),value=text});
                string button=Find(client.Tool("inspect_controls",inspect),"invoke","生成预览");
                client.Tool("invoke_control",new{workspace_id=id,control_id=button});
                Check(SpinWait.SpinUntil(()=>((string)client.Tool("inspect_controls",inspect)["text"]).Contains("「"+text+"」"),3000),
                    "No observable result through actual MCP");
                client.Tool("revoke_permission",new{workspace_id=id,permission="all"});
                owner.Stop("测试关闭共享");
                Check(window.HasSameOwner(),"Shared process was stopped");
            }
        }

        private static int OnTestDesktop(string name)
        {
            DesktopNative.VerifyDesktop(name);
            string root = AppDomain.CurrentDomain.BaseDirectory;
            string path = Path.Combine(root, "FixtureControls.exe");
            string desktop = DesktopNative.LocalDesktopPath(name);
            using (var job = DesktopNative.NewJob(privateBrowser: true))
            {
                var a = DesktopNative.LaunchChild(job, path, "", desktop, root, null);
                try
                {
                    WindowTarget one = FindWindow(a.pid);
                    var b = DesktopNative.LaunchChild(job, path, "", desktop, root, null);
                    try
                    {
                        WindowTarget two = FindWindow(b.pid);
                        Check(a.pid != b.pid && one.Handle != two.Handle && one.Title == two.Title, "fixture collision");
                        Exercise(one, two);
                        ThroughMcp(two);
                        Withdraw(one);
                        Upgrade(one, two, false);
                        Upgrade(one, two, true);
                    }
                    finally { DesktopNative.CloseHandle(b.process); }
                }
                finally { DesktopNative.CloseHandle(a.process); }
            }
            return 0;
        }

        internal static int Run(string[] args)
        {
            string root = AppDomain.CurrentDomain.BaseDirectory;
            Guid key;
            if (args.Length == 2 && Guid.TryParseExact(args[1], "N", out key))
            {
                string desktop = "LightSpace_" + key.ToString("N");
                DesktopNative.VerifyDesktop(desktop);
                try { return OnTestDesktop(desktop); }
                catch (Exception ex)
                {
                    File.WriteAllText(Path.Combine(root, desktop + ".log"), ex.ToString());
                    return 1;
                }
            }
            Check(args.Length == 1, "unexpected test arguments");
            key = Guid.NewGuid();
            string name = "LightSpace_" + key.ToString("N");
            IntPtr before = GetForegroundWindow();
            IntPtr desk = DesktopNative.CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x01ff, IntPtr.Zero);
            Check(desk != IntPtr.Zero, "test desktop");
            try
            {
                DesktopNative.EnsureNonInput(desk);
                using (var job = DesktopNative.NewJob(privateBrowser: true))
                {
                    var test = DesktopNative.LaunchChild(job, typeof(SharedWindowTests).Assembly.Location, "--shared-window " + key.ToString("N"),
                        DesktopNative.LocalDesktopPath(name), root, null);
                    try
                    {
                        int code;
                        Check(DesktopNative.WaitForSingleObject(test.process, 30000) == 0, "timeout");
                        string log = Path.Combine(root, name + ".log");
                        if (File.Exists(log)) Console.WriteLine(File.ReadAllText(log));
                        Check(GetExitCodeProcess(test.process, out code) && code == 0, "test process");
                        DesktopNative.EnsureNonInput(desk);
                        Console.WriteLine("PASS local revoke across changed codes, timeout, declined scope, wrong peer and pending remote release");
                        Console.WriteLine("PASS existing identical windows over stdio MCP: chat preparation, read-only, denied/approved scope change, pause, revoked/stale edits, secret exclusion, button readback, non-ownership. Foreground unchanged: " + (before == GetForegroundWindow()));
                        return 0;
                    }
                    finally { DesktopNative.CloseHandle(test.process); }
                }
            }
            finally { DesktopNative.CloseDesktop(desk); }
        }
    }
}
