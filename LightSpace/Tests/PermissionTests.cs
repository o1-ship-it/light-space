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
                    "list_windows", "capture_window", "capture_workspace", "read_note", "update_note", "list_files",
                    "read_file", "write_output", "list_pages", "open_page", "read_page", "scroll_page",
                    "inspect_controls", "invoke_control", "set_control_text", "pause_workspace", "revoke_permission", "stop_workspace" };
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
            Console.WriteLine("PASS: 22 named tools, framing, no task, no raw commands or unrecognized parameters");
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
                Check(((Map)schema["properties"]).Count == 6 && ((object[])schema["required"]).Length == 0, "Proposal schema missing");
                foreach (var bad in new object[] {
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
                client.Tool("revoke_permission", new { workspace_id = id.workspace_id, permission = "all" });
                Check(owner.State().Code == null && owner.State().Space.Valid, "Completion should release only assistant");
            }
            owner.Stop("申请验收");
            Console.WriteLine("PASS: structured MCP push, unsafe requests, scope, conflict, reduced approval and completion");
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
