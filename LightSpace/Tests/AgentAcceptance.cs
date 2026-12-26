using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // Opt-in only. No account creation, input injection, user windows or real documents.
    internal static class AgentAcceptance
    {
        private static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        private static T Field<T>(object value, string name)
        {
            return (T)value.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(value);
        }

        private static AgentChannel Channel(Workspace space)
        {
            return Field<AgentChannel>(Field<AgentTask>(space, "agent"), "channel");
        }

        private static string CheckTask(Workspace space, uint minimum)
        {
            var channel = Channel(space);
            var process = Field<AgentProcess>(channel, "worker");
            var folder = Field<AgentFolder>(channel, "folder");
            var station = Field<PrivateStation>(channel, "station");
            Check(space.IsAgent && channel.IsValid && process.Alive && process.Count >= minimum &&
                Directory.Exists(folder.Home) && station.DesktopPath.IndexOf("WinSta0", StringComparison.OrdinalIgnoreCase) < 0,
                "Expected an active private station and contained task");
            Console.WriteLine("Verified " + space.Mode + " job members: " + process.Count);
            return folder.Root;
        }

        private static void Denied(Action act, string reason)
        {
            try { act(); }
            catch (InvalidOperationException) { return; }
            catch (ArgumentException) { return; }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }
            throw new Exception(reason);
        }

        private static void End(Coordinator owner, string root)
        {
            owner.Stop("独立账户验收");
            var state = owner.State();
            Check(!state.CleanupFailed && state.Space == null && !state.Approved &&
                !Directory.Exists(root), "Independent task did not stop cleanly");
        }

        private static void Inspect(Map data)
        {
            string text = Wire.Encode(data);
            Check(!text.Contains("S-1-5-") && !text.Contains("LightSpace-Task-") &&
                  !text.Contains("binding.bin") && !text.Contains("LightSpace_TestUI_") &&
                  !text.Contains("LightSpace.Identity") && !text.Contains("ProgramData"), "Host detail in MCP response");
        }

        internal static void Notes(Coordinator owner)
        {
            Denied(delegate { using (new Workspace(new Options { Kind = SpaceKind.Window, UseAgent = true })) { } },
                "Independent account accepted a host window");
            Denied(delegate { using (new Workspace(new Options { Kind = SpaceKind.Reader, UseAgent = true, UseLocalProxy = true })) { } },
                "Independent account accepted host proxy settings");
            bool cancelled = false;
            try { using (new AgentChannel(new CancellationToken(true))) { } }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled, "Cancelled launch started a user process");

            var elapsed = Stopwatch.StartNew();
            owner.Start(new Options { UseAgent = true, Kind = SpaceKind.Note, NoteTitle = "独立便笺", NoteBody = "测试像素 A" });
            var space = owner.State().Space;
            string root = CheckTask(space, 2);
            Console.WriteLine("Note startup: " + elapsed.ElapsedMilliseconds + " ms");
            using (var client = new Client())
            {
                var request = new { mode = "note", purpose = "核对便笺画布与身份", permissions = new[] { "read", "write", "view" },
                    duration_minutes = 3, one_frame = false, require_agent = true };
                var pending = client.Tool("request_access", request);
                Inspect(pending);
                Check(Equals(pending["requireAgent"], true) && !pending.ContainsKey("workspace_id") &&
                    !pending.ContainsKey("executionIdentity") && !owner.State().Approved, "Pre-approval state leak");
                var downgrade = client.Raw("request_access", new { mode = "note", purpose = request.purpose,
                    permissions = request.permissions, duration_minutes = 3, one_frame = false, require_agent = false });
                Check(Equals(Wire.Field(downgrade, "isError"), true) && owner.State().Request.RequireAgent,
                    "Changed an outstanding identity constraint");
                owner.Authorize((string)pending["code"], Rights.View | Rights.Read | Rights.Write, false, 2);
                var status = client.Tool("get_workspace_status", new { });
                var id = new { workspace_id = (string)status["workspace_id"] };
                var resources = client.Tool("list_authorized_resources", id);
                var list = client.Tool("list_workspaces", new { });
                foreach (var meta in new[] { status, resources, (Map)((object[])list["workspaces"])[0] })
                {
                    Inspect(meta);
                    Check(Equals(meta["executionIdentity"], "light_space_agent"), "Non-agent execution reported");
                }
                Check(Equals(((Map)resources["resources"])["canControlHost"], false) && (int)status["expiresIn"] <= 120,
                    "Overbroad consent");
                elapsed.Restart();
                byte[] a = (byte[])client.Tool("capture_workspace", id)["png"];
                Check(a.SequenceEqual(space.LastFrame.Png) && space.LastFrame.Source.Contains("画布"), "Wrong note source");
                Console.WriteLine("Note frame (real stdio MCP): " + elapsed.ElapsedMilliseconds + " ms");
                var text = "你好，轻境！这是第一次 Codex 联调测试。";
                client.Tool("update_note", new { id.workspace_id, title = "独立便笺", body = text });
                Check(space.LastFrame == null && Equals(client.Tool("read_note", id)["body"], text), "Stale note after write");
                // Rate limiting applies across edits. Keep the real production interval.
                Thread.Sleep(1050);
                byte[] b = (byte[])client.Tool("capture_workspace", id)["png"];
                Check(!a.SequenceEqual(b) && b.SequenceEqual(space.Capture().Png), "Stale or inconsistent note pixels");
                client.Tool("update_note", new { id.workspace_id, title = "分页样本",
                    body = String.Join("\r\n", Enumerable.Range(1, 50).Select(n => "第 " + n + " 行")) });
                Check(space.PageCount > 1 && space.Page == 1, "Expected multiple pages");
                var first = space.Capture();
                space.ShowPage(2);
                Check(space.Page == 2 && !first.Png.SequenceEqual(space.LastFrame.Png), "Page turn returned stale pixels");
                space.ShowPage(1);
                Check(first.Png.SequenceEqual(space.LastFrame.Png), "First page no longer matches");
                client.Tool("revoke_permission", new { id.workspace_id, permission = "all" });
                Check(!owner.State().Approved && space.Valid, "Revoking a connection must release only that connection");
            }
            End(owner, root);
            Check(!String.Join("", owner.History()).Contains("测试像素"), "Private note text found in log");
            Console.WriteLine("PASS: required identity, reduced approval, verified backing surface, new pixels, paging and cleanup");
        }

        internal static void Files(Coordinator owner)
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Sample-" + Guid.NewGuid().ToString("N"));
            string input = Path.Combine(path, "原始样本.md"), extra = Path.Combine(path, "后来新增.txt");
            string export = Path.Combine(path, "人工另存.txt");
            Directory.CreateDirectory(path);
            try
            {
                File.WriteAllText(input, "快照原文 🌱", new UTF8Encoding(true));
                owner.Start(new Options { Kind = SpaceKind.Files, UseAgent = true, Folder = path, AllowOutputs = true });
                var space = owner.State().Space;
                string root = CheckTask(space, 2);
                Check(space.Inputs.SequenceEqual(new[] { "原始样本.md" }), "Incorrect input set");
                File.WriteAllText(input, "本机新版本", new UTF8Encoding(false));
                File.WriteAllText(extra, "授权后创建的本机文件");
                using (File.Open(input, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    Check(space.ReadFile("原始样本.md", false) == "快照原文 🌱", "Live handle instead of immutable snapshot");
                    Denied(delegate { space.ReadFile("后来新增.txt", false); }, "Read a later addition");
                    Denied(delegate { space.ReadFile(input, false); }, "Read absolute path");
                    space.WriteOutput("交付.txt", "已整理的结果");
                    Check(!File.Exists(export) && space.ReadFile("交付.txt", true) == "已整理的结果", "Unexpected export");
                }
                Denied(delegate { space.Export("交付.txt", input); }, "Overwrote an input");
                space.Export("交付.txt", export);
                Check(File.ReadAllText(input) == "本机新版本" && File.ReadAllText(export) == "已整理的结果", "Unexpected host change");
                Denied(delegate { space.Export("交付.txt", export); }, "Overwrote a reviewed output");
                // A second synthetic manager sees only its own copy. A shared
                // standard account must never cause our API to alias two jobs.
                using (var second = new Workspace(new Options { Kind = SpaceKind.Files, Folder = path,
                    UseAgent = true, AllowOutputs = true }))
                {
                    var otherRoot = CheckTask(second, 2);
                    Check(otherRoot != root && second.ReadFile("原始样本.md", false) == "本机新版本" &&
                        space.ReadFile("原始样本.md", false) == "快照原文 🌱", "Concurrent snapshots mixed");
                    second.WriteOutput("交付.txt", "另一任务");
                    End(owner, root);
                    Check(second.Valid && second.ReadFile("交付.txt", true) == "另一任务", "Unrelated task stopped");
                    Denied(delegate { space.ReadFile("原始样本.md", false); }, "Late access after shutdown");
                    Denied(delegate { space.WriteOutput("迟到.txt", "拒绝"); }, "Late write after shutdown");
                }
                Console.WriteLine("PASS: separate task trees, same names, different snapshots, stopping one does not affect the other");
                owner.Start(new Options { Kind = SpaceKind.Files, UseAgent = true, SampleFiles = true });
                space = owner.State().Space;
                root = CheckTask(space, 2);
                Check((space.Available & Rights.Write) == 0 && space.Outputs.Length == 0, "Reused previous grant");
                Denied(delegate { space.WriteOutput("拒绝写入.txt", "样本"); }, "Read-only task accepted output");
                End(owner, root);
                string log = String.Join("", owner.History());
                Check(!log.Contains(path) && !log.Contains("快照原文") && !log.Contains("已整理的结果"), "Snapshot leaked into log");
                Console.WriteLine("PASS: immutable UTF-8/BOM snapshot, exclusive reopen, no live directory access, review, no overwrite, read-only reset");
            }
            finally
            {
                foreach (string file in new[] { input, extra, export }) File.Delete(file);
                Directory.Delete(path, false);
            }
        }

        internal static void Reader(Coordinator owner)
        {
            owner.Start(new Options { Kind = SpaceKind.Reader, UseAgent = true });
            var space = owner.State().Space;
            string root = CheckTask(space, 1);
            var first = space.Capture();
            Check(first.Width == 1152 && first.Height == 800 && !first.Source.Contains("Edge"), "Wrong native reader frame");
            Check(space.Scroll(100) && space.Position == 100 && !space.Capture().Png.SequenceEqual(first.Png),
                "Static reader did not refresh after scroll");
            space.ShowPage(2);
            var second = space.Capture();
            Check(space.Page == 2 && space.Position == 0 && !space.Scroll(100) &&
                !first.Png.SequenceEqual(second.Png), "Stale article frame");
            Denied(delegate { space.ShowPage(3); }, "Opened outside local allowlist");
            End(owner, root);
            Console.WriteLine("PASS: separate static reader, synthetic articles, changed pixels, rejected third page");
        }
    }
}
