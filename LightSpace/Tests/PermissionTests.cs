using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal static class PermissionTests
    {
        private static void Check(bool ok, string why) { if (!ok) throw new Exception(why); }

        private static T Field<T>(object obj, string name)
        {
            return (T)obj.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(obj);
        }

        private static string Text(Map value) { return (string)((Map)((object[])value["content"])[0])["text"]; }

        private static void Reject(Map value, string expected)
        {
            Check(Equals(Wire.Field(value, "isError"), true) && ((object[])value["content"]).Length == 1 &&
                Text(value).StartsWith(expected + " "), "Expected " + expected + " denial");
        }

        private static void Messages()
        {
            Check(NativeSurface.IsAuxiliaryWindow("UAC_InputIndicatorOverlayWnd") &&
                NativeSurface.IsAuxiliaryWindow("UAC Input Indicator") &&
                !NativeSurface.IsAuxiliaryWindow("Qt6QWindowPopupDropShadowSaveBits") &&
                !NativeSurface.IsAuxiliaryWindow("#32770"),"Application window filtering");
            foreach (var input in new[] { new byte[1], BitConverter.GetBytes(-1), BitConverter.GetBytes(Wire.MaxRequest + 1),
                new byte[] { 2,0,0,0,0 } })
            {
                bool refused = false;
                try { using (var stream = new MemoryStream(input)) Wire.Read(stream, Wire.MaxRequest); }
                catch (InvalidDataException) { refused = true; }
                catch (EndOfStreamException) { refused = true; }
                Check(refused, "Invalid frame accepted");
            }
            using (var client = new Client())
            {
                var expected = new[] { "request_access", "get_workspace_status", "list_workspaces", "list_authorized_resources",
                    "list_windows", "capture_window", "list_app_windows", "select_app_window", "app_pointer", "list_key_targets", "app_key", "list_app_commands", "invoke_app_command", "capture_app_overview", "capture_workspace", "read_note", "update_note", "list_files",
                    "read_file", "write_output", "list_pages", "open_page", "read_page", "scroll_page",
                    "inspect_controls", "invoke_control", "set_control_text", "read_lab_input", "submit_program", "get_run_result",
                    "create_report", "pause_workspace", "revoke_permission", "stop_workspace" };
                var tools = (object[])client.Call("tools/list", new { })["tools"];
                Check(client.ToolCount == expected.Length && tools.Length == expected.Length &&
                    new HashSet<string>(tools.Cast<Map>().Select(tool => (string)tool["name"])).SetEquals(expected), "Unexpected tool catalog");
                Reject(client.Raw("request_access", new { }), "no_task");
                foreach (var sample in new[] { "create_workspace", "capture_screen", "read_note", "write_output", "open_page" })
                {
                    bool refused = false;
                    try { client.Raw(sample, new { path = "fixture.ignore", unknown = 1 }); }
                    catch (ArgumentException) { refused = true; }
                    Check(refused, "Unexpected tool or parameter accepted");
                }
                Check(Equals(client.Tool("get_workspace_status", new { })["state"], "disconnected"), "Invalid access connected");
            }
            Console.WriteLine("PASS: 34 named tools, framing, no task, no raw commands or unrecognized parameters");
        }

        private static void RevokeAtChangeDeadline()
        {
            long tick=0;
            using(var owner=new Coordinator(()=>Interlocked.Read(ref tick)))
            {
                owner.Start(new Options {Kind=SpaceKind.Files,Minutes=30,SampleFiles=true,AllowOutputs=true});
                var initial=Wire.Decode(Wire.Encode(new {mode="files",purpose="检查",duration_minutes=5,
                    permissions=new[]{"read"},require_agent=false}));
                var edit=Wire.Decode(Wire.Encode(new {mode="files",purpose="追加",duration_minutes=5,
                    workspace_id=owner.State().Space.Id,permissions=new[]{"read","write"},require_agent=false}));
                foreach(var order in new[]{"withdraw","timer","deadline","decline","late"})
                {
                    var c=new Connection();
                    owner.Invoke(c,"request_access",initial);
                    owner.Authorize(c.Code,Rights.Read,false);
                    Check(!(owner.Invoke(c,"request_access",edit) is ToolFailure),"Amendment refused");
                    lock(Field<object>(owner,"gate"))
                    {
                        Interlocked.Add(ref tick,order=="deadline" ? 300000 : order=="decline" ? 119999 : 120000);
                        if(order=="timer") owner.Invoke(c,"get_workspace_status",new Map());
                        if(order=="late" || order=="decline")
                        {
                            bool timedOut;
                            Check(owner.DeclineChange(c.Code,out timedOut) && timedOut==(order=="late") &&
                                c.ChangeResult==(order=="late" ? "expired" : "declined") &&
                                c.Approved && c.Rights==Rights.Read && c.Until==c.OriginalUntil,"Bad change decision");
                        }
                        string reason;
                        Check(owner.RevokeConnection(c.LocalId,out reason) && c.EndReason==reason &&
                            reason==(order=="deadline" ? "expired" : "revoked"),
                            "Wrong final reason for "+order);
                        Check(c.Released && !owner.CanDeliver(c) && c.Rights==Rights.None &&
                            !owner.DeclineChange(c.Code) && owner.State().Code==null,"Revoked grant revived");
                    }
                }
            }
            Console.WriteLine("PASS amendment deadline, both withdrawal orders, grant expiry, timely and late refusal");
        }

        private static void NotificationAfterOpen()
        {
            bool visible=true;
            var noticeState=new ManagerForm.ApprovalNotice();
            int alerts=0;
            var s=new Snapshot {Code="FIRST",PairSeconds=120};
            Action show=delegate { visible=true; };
            Action<string,string> notice=delegate(string title,string text) {
                Check(visible && text.Contains(s.Code) && text.Contains(s.PairSeconds+" 秒") &&
                    title.Contains("追加")==s.Changing,"Wrong or invisible approval notification");
                ++alerts;
            };
            noticeState.TrySend(s,0,show,notice);
            visible=false; // User opens the initial request from the system tray.
            noticeState.TrySend(s,0,show,notice);
            s.Approved=true;
            s.Code="ROTATED";
            noticeState.TrySend(s,0,show,notice);
            Check(!visible && alerts==1,"Repeated an old or approved request");
            s.Code="NEXT";
            s.Approved=false;
            s.Changing=true;
            s.PairSeconds=105;
            noticeState.TrySend(s,0,show,notice);
            Check(visible && alerts==2,"No second prompt after first was opened");
            visible=false;
            noticeState.TrySend(s,0,show,notice);
            Check(!visible && alerts==2,"Reissued the same change");
            Console.WriteLine("PASS notification dispatch after opening initial request; simulated tray, no repeated prompt");
            var second=new ManagerForm.ApprovalNotice();
            int calls=0;
            Action fail=delegate { calls++; throw new System.ComponentModel.Win32Exception(); };
            Check(!second.TrySend(s,0,fail,notice) && !second.TrySend(s,1999,fail,notice) && calls==1,
                "Icon failure retried too soon");
            Check(!second.TrySend(s,2000,show,delegate {fail();}) && visible && calls==2,
                "Failed balloon hid the recovery icon");
            Check(!second.TrySend(s,5999,show,notice) && second.TrySend(s,6000,show,notice) &&
                !noticeState.TrySend(s,7000,show,notice) && alerts==3,"Paired retry or duplicate");
            s.Code="NEW";
            foreach(long tick in new long[]{0,2000,6000,12000,30000}) second.TrySend(s,tick,fail,notice);
            Check(calls==5,"Unbounded notification retries");
            s.Code="FRESH";
            Check(second.TrySend(s,0,show,notice) && alerts==4,"Old retry budget blocked new decision");
            Console.WriteLine("PASS independent notice state, icon failure, retained icon, bounded recovery and new request");
        }

        internal static int StatusAfterRelease()
        {
            ModePolicy();
            NotificationAfterOpen();
            RevokeAtChangeDeadline();
            long tick=100;
            using(var owner=new Coordinator(()=>Interlocked.Read(ref tick)))
            using(var server=new AccessServer(owner))
            {
                Check(SpinWait.SpinUntil(()=>server.Available,3000),"Test pipe unavailable");
                using(var client=new Client())
                {
                    var ask=new {mode="application",prepare=true,app_name="模拟编辑器",
                        purpose="仅核对样本",require_agent=true,permissions=new[]{"read"},duration_minutes=5};
                    foreach(var reason in new[]{"declined","expired","revoked"})
                    {
                        bool grant=reason=="revoked";
                        if(grant) owner.Start(new Options {Kind=SpaceKind.Files,Minutes=5,SampleFiles=true});
                        var proposal=client.Tool("request_access",grant ? (object)new {} : ask);
                        string code=(string)proposal["code"];
                        if(grant) owner.Authorize(code,Rights.Read,false);
                        var delay=Task.Run(delegate {
                            Thread.Sleep(160);
                            if(reason=="expired") Interlocked.Add(ref tick,120001);
                            else Check(owner.Revoke(code),"Release failed");
                        });
                        if(grant) delay.Wait();
                        var status=client.Tool("get_workspace_status",grant ? (object)new {} : new {mode="application",wait_seconds=3});
                        delay.Wait();
                        Check(Equals(status["state"],"disconnected") && status.Count==2 &&
                            Equals(Wire.Field(status,"reason"),reason) && owner.State().Code==null,
                            "Unexpected terminal metadata for "+reason+": "+Wire.Encode(status));
                        Check(client.Tool("get_workspace_status",new {}).Count==1,"Replayed old terminal state");
                        if(grant) owner.Stop("仅测试状态");
                    }
                }
            }
            Console.WriteLine("PASS: real MCP pending decline, timer expiry, revoke, no data or replay");
            return 0;
        }

        private static void ModePolicy()
        {
            foreach (string mode in new[]{"window","browser","application","files","lab"})
            foreach (string route in new[]{"independent","current_user","shared_window","unknown","",null})
            foreach (bool agent in new[]{true,false})
            {
                var args=new Map{{"mode",mode},{"permissions",new object[]{"read"}},{"purpose","测试模式"},
                    {"duration_minutes",3},{"require_agent",agent},{"execution_mode",route},{"prepare",true}};
                bool valid=mode=="window" ? route=="shared_window" && !agent :
                    (mode=="browser" || mode=="application") && route==(agent?"independent":"current_user");
                Check(Operation.Valid("request_access",args)==valid,"route combination");
                if(valid)
                {
                    var proposal=new Proposal(args);
                    Check(proposal.AllowsIdentity(agent) && !proposal.AllowsIdentity(!agent),"route identity");
                    var legacy=new Map(args);
                    legacy.Remove("execution_mode");
                    Check(!proposal.Matches(new Proposal(legacy)),"route lost during retry");
                }
                args["app_name"]="图形工作台";
                Check(Operation.Valid("request_access",args)==(valid && mode=="application"),"named route");
                args.Remove("app_name");
                args["start_url"]="https://example.org/";
                Check(Operation.Valid("request_access",args)==(valid && mode=="browser" && agent),"site identity");
                args.Remove("start_url");
                args.Remove("require_agent");
                Check(!Operation.Valid("request_access",args),"implicit account");
            }
            var old=new Map{{"mode","application"},{"permissions",new object[]{"read"}},{"purpose","旧版"},
                {"duration_minutes",3},{"require_agent",false},{"app_name","测试"},{"prepare",true}};
            Check(!Operation.Valid("request_access",old),"legacy false cannot launch named app");
            old["require_agent"]=true;
            Check(Operation.Valid("request_access",old),"legacy independent proposal");
            Console.WriteLine("PASS explicit route/identity matrix, legacy named launch and site binding");
        }

        private static void PendingExpiry()
        {
            long now = 100;
            using (var broker = new Coordinator(() => Interlocked.Read(ref now)))
            {
                broker.Start(new Options { Kind = SpaceKind.Files, Minutes = 10, SampleFiles = true });
                var connection = new Connection();
                broker.Invoke(connection, "request_access", new Map());
                Interlocked.Add(ref now, 120001);
                bool refused = false;
                try { broker.Authorize(connection.Code, Rights.Read, false); }
                catch (InvalidOperationException) { refused = true; }
                Check(refused && SpinWait.SpinUntil(() => broker.State().Code == null, 2000) &&
                    !broker.CanDeliver(connection) && broker.State().Space.Valid, "Pair code did not expire");
                Console.WriteLine("PASS: pairing lifetime is independent of the longer local task");
            }
        }

        private static void PushRequests(Coordinator owner)
        {
            owner.Start(new Options { Kind = SpaceKind.Files, Minutes = 10, SampleFiles = true, AllowOutputs = true });
            using (var client = new Client())
            {
                var request = new { mode = "files", purpose = "整理样本甲", permissions = new[] { "read", "write" }, duration_minutes = 3 };
                var schema = (Map)((Map)((object[])client.Call("tools/list", new { })["tools"])[0])["inputSchema"];
                Check(((Map)schema["properties"]).Count == 11 && ((Map)schema["properties"]).ContainsKey("execution_mode") && ((object[])schema["required"]).Length == 0, "Proposal schema missing");
                foreach (var bad in new object[] {
                    new { mode="application",purpose="x",app_name=@"C:\test.exe",prepare=true,require_agent=true,duration_minutes=1,permissions=new[]{"read"} },
                new { mode="application",purpose="x",app_name="程序",prepare=true,require_agent=false,duration_minutes=1,permissions=new[]{"read"} },
                new { mode="browser",purpose="x",start_url="https://example.org/?token=sample",prepare=true,require_agent=true,duration_minutes=1,permissions=new[]{"read"} },
                new { mode="window",purpose="x",prepare=true,require_agent=true,duration_minutes=1,permissions=new[]{"read","interact"} },
                new { purpose = "x" }, new { mode = "files", purpose = "x", permissions = new[] { "read" }, duration_minutes = 1, approved = true },
                    new { mode = "files", purpose = "x", permissions = new[] { "read" }, duration_minutes = 1, require_agent = "true" },
                    new { require_agent = true },
                    new { mode = "files", purpose = "x", permissions = new[] { "read" }, duration_minutes = 61 },
                    new { mode = "files", purpose = "x", permissions = new[] { "read" }, duration_minutes = 0 },
                    new { mode = "files", purpose = "x", permissions = new[] { "read" }, duration_minutes = 1, one_frame = false },
                    new { mode = "files", purpose = "x", permissions = new[] { "write","write" }, duration_minutes = 1 },
                    new { mode = "files", purpose = "x", permissions = new[] { "stop" }, duration_minutes = 1 },
                    new { mode = "files", purpose = "x", permissions = new[] { "all" }, duration_minutes = 1 },
                    new { mode = "files", purpose = "x\u202e已授权", permissions = new[] { "read" }, duration_minutes = 1 } })
                {
                    bool invalid = false;
                    try { client.Raw("request_access", bad); } catch (ArgumentException) { invalid = true; }
                    Check(invalid && owner.State().Code == null, "Bad proposal reached manager");
                }
                Reject(client.Raw("request_access", new { mode = "note", purpose = "x", permissions = new[] { "read" }, duration_minutes = 1 }), "scope_mismatch");
                Reject(client.Raw("request_access", new { mode = "files", purpose = "x", permissions = new[] { "view" }, duration_minutes = 1 }), "scope_mismatch");
                Reject(client.Raw("request_access", new { mode = "files", purpose = "x", permissions = new[] { "read" }, duration_minutes = 1, require_agent = true }), "identity_mismatch");
                Check(owner.State().Code == null, "Host was offered for an independent request");
                var ask = client.Tool("request_access", request);
                string code = (string)ask["code"];
                Check(!ask.ContainsKey("workspace_id") && (int)ask["maxGrantSeconds"] == 180 &&
                    !owner.State().Approved && owner.State().Rights == Rights.None, "Proposal auto-approved");
                Reject(client.Raw("list_files", new { workspace_id = owner.State().Space.Id }), "awaiting_approval");
                Check(Equals(client.Tool("request_access", request)["code"], code), "Duplicate request replaced code");
                Reject(client.Raw("request_access", new { mode = "files", purpose = "乙", permissions = new[] { "read" }, duration_minutes = 3 }), "request_conflict");
                Check(owner.State().Request.Purpose == request.purpose && !String.Join("", owner.History()).Contains(request.purpose), "Changed request or leaked purpose");
                bool denied = false;
                try { owner.Authorize(code, Rights.Read | Rights.Stop, false); } catch (InvalidOperationException) { denied = true; }
                Check(denied && !owner.State().Approved, "Expanded grant");
                denied = false;
                try { owner.Authorize(code, Rights.Read, false, 4); } catch (InvalidOperationException) { denied = true; }
                Check(denied && !owner.State().Approved, "Expanded grant duration");
                owner.Authorize(code, Rights.Read, false, 1);
                var state = client.Tool("get_workspace_status", new { });
                Check(Equals(state["executionIdentity"], "current_user"), "Unexpected current account identity");
                var id = new { workspace_id = state["workspace_id"] };
                Check((int)state["expiresIn"] <= 60 && (int)client.Tool("list_authorized_resources", id)["expiresIn"] <= 60 &&
                    ((object[])state["permissions"]).Length == 1, "Grant not narrowed");
                Reject(client.Raw("write_output", new { workspace_id = id.workspace_id, name = "x.txt", text = "x" }), "not_granted");
                var ack=client.Tool("revoke_permission", new { workspace_id = id.workspace_id, permission = "all" });
                Check(Equals(ack["revoked"],"all") && Equals(client.Tool("get_workspace_status",new {})["state"],"disconnected"),
                    "Missing full revocation acknowledgement");
                Check(Equals(Wire.Field(client.Raw("list_files",id),"isError"),true),"Old task accessible after release");
                Check(owner.State().Code == null && owner.State().Space.Valid, "Completion should release only assistant");
            }
            owner.Stop("申请验收");
            Console.WriteLine("PASS: structured MCP push, unsafe requests, scope, conflict, reduced approval and completion");
        }

        private static void PendingChange()
        {
            long tick=50;
            using(var c=new Coordinator(()=>Interlocked.Read(ref tick)))
            {
                var a=new Connection();
                c.Start(new Options {Kind=SpaceKind.Files,Minutes=15,SampleFiles=true,AllowOutputs=true});
                var space=c.State().Space;
                var ask=Wire.Decode(Wire.Encode(new{mode="files",purpose="读样本",duration_minutes=6,
                    permissions=new[]{"read"},require_agent=false}));
                c.Invoke(a,"request_access",ask);
                string first=a.Code;
                c.Authorize(first,Rights.Read,false);
                var extension=Wire.Decode(Wire.Encode(new {mode="files",purpose="生成样本结果",duration_minutes=10,
                    permissions=new[]{"read","write"},require_agent=false,workspace_id=space.Id}));
                var wrong=new Map(extension);
                wrong["require_agent"]=true;
                Check(c.Invoke(a,"request_access",wrong) is ToolFailure && c.State().Approved,"Changed identity");
                wrong=new Map(extension);
                wrong["workspace_id"]=Guid.NewGuid().ToString("N");
                Check(c.Invoke(a,"request_access",wrong) is ToolFailure && c.State().Approved,"Wrong task");
                Check(c.Invoke(new Connection(),"request_access",extension) is ToolFailure,"Different connection");
                c.Pause(true);
                Check(c.Invoke(a,"request_access",extension) is ToolFailure,"Paused grant");
                c.Pause(false);
                Check(!(c.Invoke(a,"request_access",extension) is ToolFailure) && !c.State().Approved,"Unexpected grant");
                bool invalid=false;
                try { c.Authorize(first,Rights.Read|Rights.Write,false); } catch(InvalidOperationException) { invalid=true; }
                string second=a.Code;
                Interlocked.Add(ref tick,60000);
                Check(invalid && !(c.Invoke(a,"request_access",extension) is ToolFailure) &&
                    second==a.Code && c.State().PairSeconds==60,"Old consent or replay extended grant");
                Interlocked.Add(ref tick,60001);
                var status=c.Invoke(a,"get_workspace_status",new Map());
                Check(!(status is ToolFailure) && c.State().Space==space && c.State().Approved && a.Code!=second &&
                    a.Rights==Rights.Read && a.ChangeResult=="expired" && c.State().PairSeconds==240,"Timeout expanded rights");
                Check(!(c.Invoke(a,"request_access",extension) is ToolFailure),"Change was lost");
                c.Authorize(a.Code,Rights.Read|Rights.Write,false,10);
                Check(c.State().Approved && c.State().PairSeconds==240 && a.Rights==(Rights.Read|Rights.Write),
                    "Reauthorization extended connection");
            }
            Console.WriteLine("PASS consent change: wrong pipe, ID, identity, pause, old code, pending replay, timeout, deadline");
        }

        private static void GrantExpiry()
        {
            long time = 1000;
            using (var broker = new Coordinator(() => Interlocked.Read(ref time)))
            {
                broker.Start(new Options { Kind = SpaceKind.Files, Minutes = 10, SampleFiles = true });
                var client = new Connection();
                var args = Wire.Decode(Wire.Encode(new { mode = "files", purpose = "审核", permissions = new[] { "read" }, duration_minutes = 1 }));
                broker.Invoke(client, "request_access", args);
                Interlocked.Add(ref time, 90000);
                broker.Authorize(client.Code, Rights.Read, false);
                Check(broker.State().PairSeconds == 60, "Approval did not start timer");
                Interlocked.Add(ref time, 59000);
                broker.Authorize(client.Code, Rights.Read, false);
                broker.Invoke(client, "request_access", args);
                Check(broker.State().PairSeconds == 1, "Update reset deadline");
                var t = broker.State().Space;
                var gate = Field<object>(Field<FileTask>(t, "files"), "gate");
                Task<object> result;
                lock (gate)
                {
                    result = Task.Run(() => broker.Invoke(client, "read_file", new Map {
                        { "workspace_id", t.Id }, { "source", "input" }, { "name", "项目计划.md" } }));
                    Check(SpinWait.SpinUntil(() => broker.State().Busy, 3000), "Read did not start");
                    Interlocked.Add(ref time, 1000);
                }
                Check(result.Wait(3000) && result.Result is ToolFailure && !broker.CanDeliver(client), "Read leaked after expiry");
                Check(SpinWait.SpinUntil(() => broker.State().Code == null, 2000) && broker.State().Space == t && t.Valid,
                    "Expired grant did not leave task intact");
                var fresh = new Connection();
                args["duration_minutes"] = 60;
                broker.Invoke(fresh, "request_access", args);
                broker.Authorize(fresh.Code, Rights.Read, false);
                Check(broker.State().PairSeconds == broker.State().Seconds && !broker.CanDeliver(client), "Local task deadline exceeded");
            }
            Console.WriteLine("PASS: approval time, no renewal, in-flight suppression, automatic disconnect and local task cap");
        }

        private static void ConcurrentRevocation(Coordinator owner)
        {
            owner.Start(new Options { Kind = SpaceKind.Files, SampleFiles = true, AllowOutputs = true });
            using (var client = new Client())
            {
                string code = (string)client.Tool("request_access", new { })["code"];
                using (var interloper = new Client())
                {
                    Reject(interloper.Raw("request_access", new { }), "connection_unavailable");
                    Check(owner.State().Code == code && !owner.State().Approved, "Another connection took the slot");
                }
                owner.Authorize(code, Rights.Write, false);
                var t = owner.State().Space;
                var status = client.Tool("get_workspace_status", new { });
                string id = (string)status["workspace_id"];
                var task = new { workspace_id = id };
                var allowed = client.Tool("list_authorized_resources", task);
                var scope = (Map)allowed["resources"];
                Check(scope["inputCount"] == null && scope["text"] == null && Equals(scope["canExport"], false) &&
                    Equals(scope["write"], "staged_text_only") && !Wire.Encode(allowed).Contains(t.Inputs[0]), "Write grant disclosed inputs");
                Reject(client.Raw("list_files", task), "not_granted");
                bool refused = false;
                try { owner.Authorize(code, Rights.View, false); } catch (InvalidOperationException) { refused = true; }
                Check(refused && owner.State().Rights == Rights.Write, "Invalid grant changed rights");
                owner.Authorize(code, Rights.Read, false);
                var test = new { workspace_id = id, source = "input", name = "项目计划.md" };
                var gate = Field<object>(Field<FileTask>(t, "files"), "gate");
                foreach (var action in new[] { "pause", "edit", "revoke" })
                {
                    Task<Map> io;
                    lock (gate)
                    {
                        io = Task.Run(() => client.Raw("read_file", test));
                        Check(SpinWait.SpinUntil(() => owner.State().Busy, 3000), "Operation never started");
                        if (action == "pause") owner.Pause(true);
                        else if (action == "edit") owner.Authorize(code, Rights.Write, false);
                        else owner.Revoke(code);
                    }
                    Check(io.Wait(5000), "In-flight read stalled");
                    Check(Equals(Wire.Field(io.Result, "isError"), true) && !Text(io.Result).Contains("摄影作品"), "Read leaked after " + action);
                    if (action == "pause") { Reject(io.Result, "expired"); owner.Pause(false); }
                    if (action == "edit")
                    {
                        Reject(io.Result, "expired");
                        Reject(client.Raw("read_file", test), "not_granted");
                        owner.Authorize(code, Rights.Read, false);
                    }
                }
                Check(!owner.State().Approved && owner.State().Space == t && t.Valid && t.ReadFile("项目计划.md", false).Contains("摄影作品"),
                    "Local task should survive connection revocation");
            }
            owner.Stop("权限并发验收");
            Console.WriteLine("PASS: competing connection denied, write-only metadata, in-flight read suppressed on pause, grant change and revoke");
        }

        private static void PreviewPriority(Coordinator owner)
        {
            owner.Start(new Options { Kind = SpaceKind.Note, NoteTitle = "原文" });
            var t = owner.State().Space;
            var client = new Connection();
            owner.Invoke(client, "request_access", new Map());
            owner.Authorize(client.Code, Rights.View | Rights.Write, true);
            var update = new Map { {"workspace_id", t.Id}, {"title", "不可写入"}, {"body", "测试"} };

            // A local operator is never treated as a scheduled preview. A
            // delayed timer is dropped if the task was claimed after Sync.
            owner.Local(t, x =>
            {
                Check(!owner.Local(x, y => { throw new Exception("Ran competing preview"); }, null, true),
                    "Automatic preview must yield");
                Check(Wire.Encode(owner.Invoke(client, "update_note", update)).Contains("busy "),
                    "A human operation was queued over");
            }, null);
            owner.Local(t, x =>
            {
                var capture = owner.Invoke(client, "capture_workspace", new Map {{"workspace_id", x.Id}});
                Check(capture is ToolFailure && Wire.Encode(capture).Contains("busy ") && client.LastCapture == 0 &&
                    owner.State().OneFrame, "Bounded wait spent a capture or its rate limit");
            }, null, true);

            foreach (string action in new[] { "pause", "edit", "revoke" })
            {
                owner.Local(t, x =>
                {
                    var pending = Task.Run(() => owner.Invoke(client, "update_note", update));
                    Check(SpinWait.SpinUntil(() => Field<int>(owner, "previewWaiters") > 0, 2000), "No preview wait");
                    if (action == "pause") { owner.Pause(true); owner.Pause(false); }
                    else if (action == "edit") owner.Authorize(client.Code, Rights.Write, false);
                    else owner.Revoke(client.Code);
                    Check(pending.Wait(2000) && pending.Result is ToolFailure && Wire.Encode(pending.Result).Contains("expired "),
                        "A command survived " + action);
                }, null, true);
                Check(t.Title == "原文" && !owner.State().Busy, "Pending write ran after " + action);
            }
            owner.Stop("自动预览并发验收");
            Console.WriteLine("PASS: previews yield, bounded wait preserves single frame, pending writes cancelled on pause, edit and revoke");
        }

        internal static void Run(Coordinator owner)
        {
            Messages();
            PendingExpiry();
            PushRequests(owner);
            GrantExpiry();
            PendingChange();
            ConcurrentRevocation(owner);
            PreviewPriority(owner);
        }

        internal static void RenewWindow(Coordinator owner)
        {
            using (var client = new Client())
            {
                string code = (string)client.Tool("request_access", new { })["code"];
                owner.Authorize(code, Rights.View, false);
                string id = (string)client.Tool("get_workspace_status", new { })["workspace_id"];
                var task = new { workspace_id = id };
                var first = client.Tool("list_windows", task);
                Check(((object[])first["windows"]).Length == 1 && !Wire.Encode(first).Contains("同名测试"),
                    "Window list exposed the desktop or a title");
                string old = (string)((Map)((object[])first["windows"])[0])["window_id"];
                owner.Authorize(code, Rights.View, true);
                var next = client.Tool("list_windows", task);
                string fresh = (string)((Map)((object[])next["windows"])[0])["window_id"];
                Check(old.Length == 32 && fresh.Length == 32 && fresh != old, "Window identifier was reused");
                Reject(client.Raw("capture_window", new { workspace_id = id, window_id = old }), "expired_id");
                var frame = client.Tool("capture_window", new { workspace_id = id, window_id = fresh });
                Check(((byte[])frame["png"]).SequenceEqual(owner.State().Space.LastFrame.Png), "Window result not the selected preview");
                Reject(client.Raw("list_windows", task), "not_granted");
            }
        }
    }
}
