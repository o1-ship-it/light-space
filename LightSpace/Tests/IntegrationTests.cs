using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal static class IntegrationTests
    {
        private static void Require(bool ok, string reason)
        {
            if (!ok) throw new Exception(reason);
        }

        private static void Denied(Map response, string code)
        {
            Require(Equals(Wire.Field(response, "isError"), true), "Expected denial: " + code);
            string text = (string)((Map)((object[])response["content"])[0])["text"];
            Require(text.StartsWith(code + " "), "Wrong denial: " + text);
        }

        private static string Approve(Coordinator owner, Client client, Rights rights, bool single)
        {
            var ask = client.Tool("request_access", new { });
            Require(Equals(ask["state"], "pending"), "Expected pending");
            string code = (string)ask["code"];
            Require(owner.State().Code == code, "Pairing mismatch");
            bool blocked = false;
            try { owner.Authorize("different", rights, single); }
            catch (InvalidOperationException) { blocked = true; }
            Require(blocked, "Mismatched approval accepted");
            owner.Authorize(code, rights, single);
            var status = client.Tool("get_workspace_status", new { });
            Require(Equals(status["state"], "connected"), "Approval failed");
            Require(Equals(status["executionIdentity"], owner.State().Space.ExecutionIdentity), "Wrong execution identity");
            return (string)status["workspace_id"];
        }

        private static void Notes(Coordinator owner, bool agent = false)
        {
            owner.Start(new Options { Kind = SpaceKind.Note, UseAgent = agent });
            Require(owner.State().Space.IsAgent == agent, "Wrong note execution account");
            using (var client = new Client())
            {
                Require(client.ToolCount == 35, "Incomplete catalog");
                Require(Equals(client.Tool("get_workspace_status", new { })["state"], "disconnected"), "Default grant");
                Denied(client.Raw("read_note", new { workspace_id = "guess" }), "not_connected");
                var pending = client.Tool("request_access", new { });
                Require(!pending.ContainsKey("workspace_id"), "Pre-approval ID leak");
                Denied(client.Raw("read_note", new { workspace_id = "guess" }), "awaiting_approval");
                string id = Approve(owner, client, Rights.Read | Rights.View, true);
                var current = new { workspace_id = id };
                Denied(client.Raw("read_note", new { workspace_id = "stale" }), "expired_id");
                Denied(client.Raw("update_note", new { workspace_id = id, title = "未授权", body = "数据" }), "not_granted");
                Denied(client.Raw("stop_workspace", current), "not_granted");
                var result = client.Tool("capture_workspace", current);
                var bytes = (byte[])result["png"];
                Require(bytes.SequenceEqual(owner.State().Space.LastFrame.Png), "MCP and preview differ");
                using (var stream = new MemoryStream(bytes))
                using (var bmp = new Bitmap(stream)) Require(bmp.Width == 960 && bmp.Height == 600, "Expected note bitmap");
                Denied(client.Raw("capture_workspace", current), "not_granted");
                Require(Equals(client.Tool("read_note", current)["title"], "本周计划"), "Bad Unicode");
                owner.Pause(true);
                Denied(client.Raw("read_note", current), "paused");
                owner.Pause(false);
                owner.Authorize(owner.State().Code, Rights.Read | Rights.Write, false);
                client.Tool("update_note", new { workspace_id = id, title = "更新后的便笺", body = "Hello 轻境 🌿" });
                Require(Equals(client.Tool("read_note", current)["body"], "Hello 轻境 🌿"), "Update failed");
                client.Tool("revoke_permission", new { workspace_id = id, permission = "read" });
                Denied(client.Raw("read_note", current), "not_granted");
                owner.Revoke(owner.State().Code);
                Require(!owner.State().Approved, "Revocation failed");
                Require(Equals(Wire.Field(client.Raw("read_note", current), "isError"), true), "Read after revocation");
            }
            owner.Stop("便笺验收");
            Console.WriteLine("PASS: actual MCP handshake, consent, wrong code / ID, one frame, same PNG, pause, update, partial and complete revoke");
        }

        private static void FileCases(Coordinator owner, bool agent = false)
        {
            owner.Start(new Options { Kind = SpaceKind.Files, SampleFiles = true, AllowOutputs = true, UseAgent = agent });
            Require(owner.State().Space.IsAgent == agent, "Wrong file execution account");
            using (var client = new Client())
            {
                string id = Approve(owner, client, Rights.Read | Rights.Write | Rights.Stop, false);
                var list = client.Tool("list_files", new { workspace_id = id });
                Require(((object[])list["inputs"]).Length == 2, "Failed to import sample files");
                var input = client.Tool("read_file", new { workspace_id = id, source = "input", name = "项目计划.md" });
                Require(((string)input["text"]).Contains("摄影作品"), "Wrong content");
                Denied(client.Raw("read_file", new { workspace_id = id, source = "input", name = "../other.txt" }), "operation_failed");
                Denied(client.Raw("capture_workspace", new { workspace_id = id }), "not_granted");
                var output = new { workspace_id = id, name = "汇总.md", text = "周五 · 布展" };
                client.Tool("write_output", output);
                Denied(client.Raw("write_output", output), "operation_failed");
                var read = client.Tool("read_file", new { workspace_id = id, source = "output", name = output.name });
                Require(Equals(read["text"], output.text), "Staging failed");
                client.Tool("stop_workspace", new { workspace_id = id });
                Require(owner.State().Space == null && !owner.State().CleanupFailed, "Stop failed");
            }
            Console.WriteLine("PASS: file task through MCP, read, scope denial, staged text, overwrite refusal and granted stop");
        }

        private static void Reader(Coordinator owner, bool agent = false)
        {
            owner.Start(new Options { Kind = SpaceKind.Reader, UseAgent = agent });
            Require(owner.State().Space.IsAgent == agent, "Wrong reader execution account");
            using (var client = new Client())
            {
                string id = Approve(owner, client, Rights.Read | Rights.Navigate, false);
                var data = client.Tool("read_page", new { workspace_id = id, offset = 0 });
                Require(((string)data["text"]).Contains("独立阅读室"), "Wrong article");
                client.Tool("open_page", new { workspace_id = id, page = 2 });
                Denied(client.Raw("open_page", new { workspace_id = id, page = 3 }), "operation_failed");
                Denied(client.Raw("capture_workspace", new { workspace_id = id }), "not_granted");
                Require(((string)client.Tool("read_page", new { workspace_id = id, offset = 0 })["text"]).Contains("城市观察"), "Page not changed");
            }
            Require(SpinWait.SpinUntil(() => owner.State().Code == null, 3000), "Connector exit did not release grant");
            owner.Stop("阅读验收");
            Console.WriteLine("PASS: browser page scope, read and view separation, connection EOF");
        }

        private static void Expiration()
        {
            long time = 1000;
            using (var owner = new Coordinator(() => Interlocked.Read(ref time)))
            {
                owner.Start(new Options { Kind = SpaceKind.Files, Minutes = 1 });
                var client = new Connection();
                owner.Invoke(client, "request_access", new Map());
                owner.Authorize(client.Code, Rights.Read, false);
                string oldId = owner.State().Space.Id;
                Interlocked.Add(ref time, 61000);
                owner.Invoke(client, "list_files", new Map { { "workspace_id", oldId } });
                Require(!owner.CanDeliver(client), "Expired lease");
                Require(SpinWait.SpinUntil(() => owner.State().Space == null && !owner.State().Stopping, 5000), "Automatic expiry failed");
                owner.Start(new Options { Kind = SpaceKind.Files });
                Require(oldId != owner.State().Space.Id, "Task id reused");
                Require(!owner.CanDeliver(client), "Old connection accepted");
            }
            Console.WriteLine("PASS: simulated monotonic expiry, no stale authorization across tasks");
        }

        [STAThread]
        internal static int Main(string[] args)
        {
#if LIGHTSPACE_FLOW_MANAGER
            if (args.Length!=1 || args[0]!="--serial-books") return 2;
            return ApplicationTests.SerialBooks();
#else
#if LIGHTSPACE_BROWSER_CHECKS
            if (args.Length!=1 || !new[]{"--test-windowed-firefox","--live-agent","--test-chromium-shell"}.Contains(args[0])) return 2;
            Console.WriteLine("Private offline browser guard checks enabled. Never use this build as the manager.");
#endif
            try
            {
                if (args.Length == 2 && args[0] == "--check-image") return ApplicationTests.CheckImage(args[1]);
                if (args.Length == 1 && args[0] == "--app-expiry") return ApplicationTests.TicketExpiry();
                if (args.Length > 0 && args[0] == "--real-shared") return RealSharedTests.Run(args);
                if (args.Length > 0 && args[0] == "--shared-window") return SharedWindowTests.Run(args);
                if (args.Length == 1 && args[0] == "--catalog") return ApplicationTests.Catalog();
                if (args.Length == 1 && args[0] == "--input") return ApplicationTests.Input();
                if (args.Length == 1 && args[0] == "--test-windowed-firefox")
                    return LiveTests.Run(true,false,false,true,false,true);
                if (args.Length == 1 && args[0] == "--test-chromium-shell")
                    return LiveTests.Run(true,false,false,true,true);
                if (args.Length == 1 && args[0] == "--qt-press") return ApplicationTests.Qt(true);
                if (args.Length == 1 && args[0] == "--qt") return ApplicationTests.Qt();
                if (args.Length == 1 && args[0] == "--mixed") return ApplicationTests.Mixed();
                if (args.Length == 1 && args[0] == "--native-frame") return ApplicationTests.NativeFrames();
                if (args.Length == 1 && args[0] == "--background") return ApplicationTests.Background();
                if (args.Length==2 && args[0]=="--stage-human-editor") return ApplicationTests.PortableEditor(false,args[1]);
                if (args.Length == 1 && args[0] == "--intent-editor") return ApplicationTests.PortableEditor(true);
                if (args.Length == 1 && args[0] == "--current-editor") return ApplicationTests.PortableEditor(false,null,true);
                if (args.Length == 1 && args[0] == "--portable-editor") return ApplicationTests.PortableEditor();
                if (args.Length == 1 && args[0] == "--apps") return ApplicationTests.Run();
                if (args.Length == 1 && args[0] == "--lab") return LabTests.RunAll();
                if (args.Length == 1 && args[0] == "--lab-examples") return LabTests.Examples();
                if (args.Length == 1 && args[0] == "--reader-audit")
                {
                    AgentReaderTests.Run();
                    return ReaderSafetyTests.Main(args);
                }
                if (args.Length == 1 && args[0] == "--read-docs") return DocumentationCheck.Run(false);
                if (args.Length == 1 && args[0] == "--agent-docs") return DocumentationCheck.RunAgent(false);
                if (args.Length == 1 && args[0] == "--agent-docs-proxy") return DocumentationCheck.RunAgent(true);
                if (args.Length == 1 && args[0] == "--read-docs-proxy") return DocumentationCheck.Run(true);
                if (args.Length == 1 && args[0] == "--agent-codex") return CodexFixture.Run();
                if (args.Length == 2 && args[0] == "--live-codex") return CodexFixture.Run(args[1]);
                if (args.Length == 1 && args[0] == "--browser-forms")
                {
                    LiveTests.Run(false,false,false,true);
                    return LiveTests.Run(true,false,false,true);
                }
                if (args.Length == 1 && args[0] == "--live-speed") return LiveSpeed.Run();
                if (args.Length == 1 && args[0] == "--live-memory") return LiveSpeed.Run(true);
                if (args.Length == 1 && new[] { "--live", "--live-agent", "--live-docs", "--live-agent-docs",
                    "--live-docs-proxy", "--live-agent-docs-proxy" }.Contains(args[0]))
                    return LiveTests.Run(args[0].Contains("-agent"), args[0].Contains("-docs"), args[0].EndsWith("-proxy"));
                if (args.Length == 1 && args[0] == "--agent-protocol")
                {
                    AgentProtocolTests.Run();
                    return 0;
                }
                if (args.Length==1 && args[0]=="--akel-page") return ApplicationTests.AkelPage();
                if (args.Length==1 && args[0]=="--qt6-calculator") return ApplicationTests.QalPress(true,true);
                if (args.Length==1 && args[0]=="--qal-press") return ApplicationTests.QalPress(true);
                if (args.Length==1 && args[0]=="--widget-live") return ApplicationTests.WidgetLive();
                if (args.Length==1 && args[0]=="--widget-protocol") return ApplicationTests.WidgetProtocol();
                if (args.Length==1 && args[0]=="--network-config") return ApplicationTests.NetworkApps(true,true,true,true);
                if (args.Length==1 && args[0]=="--network-edit") return ApplicationTests.NetworkApps(true,true,true);
                if (args.Length==1 && args[0]=="--network-menus") return ApplicationTests.NetworkApps(true,true);
                if (args.Length==1 && args[0]=="--network-canvas") return ApplicationTests.NetworkApps(true);
                if (args.Length==1 && args[0]=="--network-apps") return ApplicationTests.NetworkApps();
                if (args.Length==1 && args[0]=="--code-project") return PermissionTests.ProjectTask();
                if (args.Length==1 && args[0]=="--code-document") return PermissionTests.CodeTask();
                if (args.Length==1 && args[0]=="--code-recovery") return PermissionTests.CodeTask(true);
                if (args.Length==1 && args[0]=="--shell-public") return PermissionTests.PublicBrowser(true,true);
                if (args.Length==1 && args[0]=="--agent-public") return PermissionTests.PublicBrowser(true);
                if (args.Length==1 && args[0]=="--browser-public") return PermissionTests.PublicBrowser();
                if (args.Length==1 && args[0]=="--delivery") return PermissionTests.DeliveryTests();
                if (args.Length==1 && args[0]=="--closure") return PermissionTests.StatusAfterRelease();
                bool smoke = args.Length == 1 && args[0] == "--agent-note";
                bool agent = smoke || (args.Length == 1 && args[0] == "--agent");
                if (!agent && args.Length != 0) return PrivateDesktop.Run(args);
                using (var owner = new Coordinator())
                using (var server = new AccessServer(owner))
                {
                    Require(SpinWait.SpinUntil(() => server.Available, 3000), "Pipe unavailable");
                    if (agent) Console.WriteLine("Real LightSpaceAgent MCP checks");
                    else PermissionTests.Run(owner);
                    Notes(owner, agent);
                    if (agent) AgentAcceptance.Notes(owner);
                    if (smoke) return 0;
                    FileCases(owner, agent);
                    if (agent) AgentAcceptance.Files(owner);
                    Reader(owner, agent);
                    if (agent) AgentAcceptance.Reader(owner);
                    Require(!owner.State().CleanupFailed, "Worker cleanup incomplete");
                    Require(!String.Join("\n", owner.History()).Contains("摄影作品"), "Private log content");
                }
                Expiration();
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
#endif
        }
    }
}
