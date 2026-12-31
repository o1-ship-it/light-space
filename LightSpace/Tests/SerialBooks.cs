// Only for the isolated serial QA build. Never include this source in a release.
#if LIGHTSPACE_FLOW_AGENT && LIGHTSPACE_CHECKS
#error Build the private agent and the QA manager separately.
#elif LIGHTSPACE_FLOW_AGENT
namespace LightSpace
{
    internal sealed partial class WebSurface
    {
        // Existing startup hook, before any client action. One fixed local inventory
        // document. Open(0) then navigates to the untouched City Bookshelf demo.
        // No client HTML, script input, new address, route or listener.
        partial void CheckPrivateDemo()
        {
            if (firefox == null || hosts.Length != 0 || route.PublicHttps || loaded != demo)
                throw new LiveFailure("scope");
            const string setup = @"function() {
                document.title='借阅清单';
                const main=document.createElement('main');
                document.body.replaceChildren(main);
                const add=(tag,text)=>{
                    const node=document.createElement(tag);
                    node.textContent=text;
                    main.appendChild(node);
                    return node;
                };
                add('h1','借阅清单');
                const filter=add('button','只看可借');
                filter.type='button';
                filter.setAttribute('aria-pressed','false');
                const status=add('p','共 3 种');
                const stock=[0,1+Math.floor(Math.random()*4),5+Math.floor(Math.random()*4)];
                const offset=Math.floor(Math.random()*3);
                const rows=['杭州|西湖边的手记|小桥','成都|茶馆的午后|盖碗','青岛|灯塔下的风|码头']
                    .map((line,i)=>{
                        const copies=stock[(i+offset)%3];
                        return {node:add('p','库存|'+line+'|'+copies),copies};
                    });
                filter.onclick=()=>{
                    const on=filter.getAttribute('aria-pressed')==='false';
                    filter.setAttribute('aria-pressed',String(on));
                    for(const row of rows)row.node.hidden=on&&row.copies===0;
                    status.textContent='共 '+rows.filter(r=>!r.node.hidden).length+' 种';
                };
                return 'ready';
            }";
            if (Script(setup) != "ready") throw new LiveFailure("result");
        }
    }
}
#elif LIGHTSPACE_CHECKS && LIGHTSPACE_FLOW_MANAGER
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal static partial class ApplicationTests
    {
        // Real stdio clients, scripted approvals. No model or human approval claim.
        internal static int SerialBooks()
        {
            return new BookFlow().Run();
        }

        private sealed class BookFlow
        {
            private const string Pin = "167BE6DF1473EBDE965074DE804D1A26DA87990C651B9EDE47A6C37790F567A0";
            private const string Alias = "离线书目编辑器", MainTitle = "shelf.txt - AkelPad";
            private const string Initial = "待核对", Offline = "离线实验页", Shelf = "轻境 · 城市书架";
            private const Rights BrowserGrant = Rights.Read | Rights.Navigate | Rights.Interact | Rights.Stop;
            private const Rights EditorGrant = Rights.Read | Rights.Interact | Rights.Menu;
            private const int Minutes = 3;
            private Coordinator owner;
            private AccessServer server;
            private string stage = "preflight", document;
            private readonly HashSet<string> codes = new HashSet<string>();

            // Only this class's fixed assertion labels may be copied to the QA log.
            private sealed class Assertion : Exception
            {
                internal Assertion(string label) : base(label) { }
            }

            private static void Check(bool ok, string label)
            {
                if (!ok) throw new Assertion(label);
            }

            private sealed class Session
            {
                internal Client Client;
                internal Workspace Task;
                internal string Id, Code, Mode, LastControl;
                internal Guid Local;
                internal object Where { get { return new { workspace_id = Id }; } }
                internal object Scan { get { return new { workspace_id = Id, offset = 0 }; } }

                internal Map Inspect()
                {
                    var page = Client.Tool("inspect_controls", Scan);
                    Check(Equals(page["site"], Mode == "browser" ? Offline : "后台应用") &&
                        page["nextOffset"] == null && page["text"] is string, "Incomplete response");
                    if (Mode == "browser") Check(Equals(page["truncated"], false), "Browser text clipped");
                    return page;
                }
            }

            private static void ExactRights(Map response, string key, Rights rights)
            {
                var actual = ((object[])response[key]).Cast<string>().ToArray();
                string[] expected = Coordinator.Names(rights);
                Check(actual.Length == expected.Length && actual.All(x => expected.Contains(x)) &&
                    actual.Distinct().Count() == expected.Length, "Unexpected rights");
            }

            private void Verify(Session s, Rights rights, bool changed = false)
            {
                var state = owner.State();
                Check(s.Task != null && s.Task == state.Space && s.Task.Id == s.Id && s.Task.Valid &&
                    s.Task.IsAgent && s.Task.ExecutionIdentity == "light_space_agent" && s.Task.Mode == s.Mode &&
                    state.Approved && state.LocalId == s.Local && state.Code == s.Code && state.Rights == rights &&
                    (server.Other == null || server.Other.State().Space == null && server.Other.State().Request == null),
                    "Unexpected manager state");
                var status = s.Client.Tool("get_workspace_status", new { mode = s.Mode });
                var scope = s.Client.Tool("list_authorized_resources", s.Where);
                foreach (var proof in new[] { status, scope })
                {
                    Check(Equals(proof["state"], "connected") && Equals(proof["workspace_id"], s.Id) &&
                        Equals(proof["mode"], s.Mode) && Equals(proof["executionMode"], "independent") &&
                        Equals(proof["executionIdentity"], "light_space_agent") &&
                        Equals(proof["engine"], s.Mode == "browser" ? BrowserEngines.WindowedFirefox : "win32") &&
                        (int)proof["expiresIn"] > 0 && (int)proof["expiresIn"] <= Minutes * 60, "Wrong grant");
                    ExactRights(proof, "permissions", rights);
                }
                var resources = (Map)scope["resources"];
                Check(Equals(status["network_scope"], s.Mode == "browser" ? "offline" : null) &&
                    Equals(resources["network_scope"], status["network_scope"]) && resources["execution"] == null &&
                    resources["pointer"] == null && resources["keyboard"] == null && resources["view"] == null &&
                    resources["write"] == null && Equals(resources["canControlHost"], false) &&
                    (!changed || Equals(status["change"], "approved")), "Expanded scope or wrong amendment");
                var list = (object[])s.Client.Tool("list_workspaces", new { })["workspaces"];
                Check(list.Length == 1 && Equals(((Map)list[0])["workspace_id"], s.Id), "Wrong workspace count");
            }

            private Session Start(Client client, AppEntry app, bool reopen, params Session[] prior)
            {
                bool web = app == null;
                string mode = web ? "browser" : "application";
                stage = web ? "browser approval" : reopen ? "reopen approval" : "editor approval";
                var rights = web ? BrowserGrant : Rights.Read;
                Check(SpinWait.SpinUntil(() => server.Available, 3000) && owner.State().Space == null &&
                    owner.State().Request == null && !owner.State().CleanupFailed, "Previous task not closed");
                var ask = new Map {
                    { "mode", mode }, { "execution_mode", "independent" }, { "require_agent", true },
                    { "prepare", true }, { "permissions", Coordinator.Names(rights) }, { "duration_minutes", Minutes },
                    { "purpose", web ? "在离线清单筛选可借书并核对书架后结束浏览" :
                        reopen ? "只读重开离线书目报告" : "核对独立编辑器中的待填书目" }
                };
                // browser_engine on MCP would require a public HTTPS start_url.
                // The simulated local chooser instead pins the offline windowed engine.
                if (!web) ask.Add("app_name", Alias);
                var pending = client.Tool("request_access", ask);
                var snapshot = owner.State();
                string code = (string)pending["code"];
                Check(Equals(pending["state"], "pending") && Equals(pending["needs_setup"], true) &&
                    Equals(pending["requireAgent"], true) && Equals(pending["executionMode"], "independent") &&
                    Equals(pending["mode"], mode) && Equals(pending["app_name"], web ? null : Alias) &&
                    pending["start_url"] == null && pending["network_scope"] == null && !pending.ContainsKey("workspace_id") &&
                    codes.Add(code) && code == snapshot.Code && snapshot.LocalId != Guid.Empty &&
                    snapshot.Request != null && snapshot.Request.Requested == rights && !snapshot.Approved &&
                    snapshot.Space == null && snapshot.Rights == Rights.None, "Premature grant");
                ExactRights(pending, "requestedPermissions", rights);
                Denied(client.Raw("inspect_controls", new { workspace_id = Guid.NewGuid().ToString("N"), offset = 0 }),
                    "awaiting_approval");
                var launch = web ? new Options { Kind = SpaceKind.Browser, Engine = BrowserEngines.WindowedFirefox,
                    UseAgent = true, Minutes = Minutes } : app.Launch(snapshot.Request);
                Check(launch.UseAgent && !launch.PublicHttps && !launch.ShareLocalProxy && launch.Pages.Length == 0 &&
                    (web || launch.ProgramDigest == app.Digest && launch.Program == app.Program), "Unsafe launch");
                owner.Start(launch, code);
                var status = client.Tool("get_workspace_status", new { mode });
                var s = new Session { Client = client, Id = (string)status["workspace_id"], Code = code,
                    Mode = mode, Task = owner.State().Space, Local = snapshot.LocalId };
                Verify(s, rights);
                foreach (var old in prior)
                {
                    Check(!old.Task.Valid && old.Id != s.Id && old.Local != s.Local &&
                        !owner.RevokeConnection(old.Local) && !owner.Revoke(old.Code), "Old authorization survived");
                    Denied(old.Client.Raw("inspect_controls", s.Scan), "not_connected");
                    Denied(client.Raw("inspect_controls", old.Scan), "expired_id");
                    Denied(client.Raw("revoke_permission", new { workspace_id = old.Id, permission = "all" }), "expired_id");
                }
                Verify(s, rights);
                Console.WriteLine("Scripted grant: {0}, independent, {1}, old clients rejected={2}",
                    mode, String.Join(",", Coordinator.Names(rights)), prior.Length);
                return s;
            }

            private void Finish(Session s)
            {
                stage = s.Mode + " release";
                if (s.Mode == "browser")
                {
                    var result = s.Client.Tool("stop_workspace", s.Where);
                    Check(Equals(result["stopped"], true) && Equals(result["cleanupConfirmed"], true), "Stop failed");
                }
                else
                {
                    var result = s.Client.Tool("revoke_permission", new { workspace_id = s.Id, permission = "all" });
                    Check(Equals(result["revoked"], "all") && owner.State().Rights == Rights.None &&
                        owner.State().Space == s.Task, "Missing full revoke");
                    Denied(s.Client.Raw("inspect_controls", s.Scan), "not_connected");
                    owner.Stop("结束书目测试", s.Task);
                }
                var final = s.Client.Tool("get_workspace_status", new { mode = s.Mode });
                var state = owner.State();
                Check(Equals(final["state"], "disconnected") && !final.ContainsKey("workspace_id") &&
                    state.Space == null && state.Code == null && !state.Stopping && !state.CleanupFailed &&
                    state.Rights == Rights.None && !s.Task.Valid, "Cleanup not confirmed");
                Denied(s.Client.Raw("inspect_controls", s.Scan), "not_connected");
                Console.WriteLine("Released and stopped {0}, cleanup confirmed", s.Mode);
            }

            private static Map Control(Map page, string action, string name, string role)
            {
                var control = ((object[])page["controls"]).Cast<Map>().Single(m => Equals(m["action"], action) &&
                    (name == null || Equals(m["name"], name)));
                Check(Equals(control["role"], role) && !control.ContainsKey("requires_scroll") &&
                    LiveCommon.IsId((string)control["control_id"]), "Unusable control");
                return control;
            }

            private static void Press(Session s, Map button)
            {
                var reply = s.Client.Tool("invoke_control", new { workspace_id = s.Id, control_id = button["control_id"] });
                Check(Equals(reply["delivered"], true), "Button delivery");
            }

            private static void Fill(Session s, Map field, string value)
            {
                var reply = s.Client.Tool("set_control_text",
                    new { workspace_id = s.Id, control_id = field["control_id"], value });
                Check(Equals(reply["delivered"], true), "Text delivery");
            }

            // An independent oracle for the fixed demo. Dynamic quantities come
            // only from the two MCP inventory snapshots, never from source files.
            private static readonly Dictionary<string, string[]> Catalog = new Dictionary<string, string[]> {
                { "杭州", new[] { "西湖边的手记", "小桥", "沿湖走过一座小桥，听雨落在荷叶上。" } },
                { "成都", new[] { "茶馆的午后", "盖碗", "竹椅与盖碗之间，藏着一段老街的故事。" } },
                { "青岛", new[] { "灯塔下的风", "码头", "海风翻过红屋顶，吹向傍晚的码头。" } }
            };

            private static string[] Lines(Map page)
            {
                return ((string)page["text"]).Replace("\r\n", "\n")
                    .Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToArray();
            }

            private sealed class Book
            {
                internal string City, Title, Keyword;
                internal int Count;
            }

            private static Book[] Inventory(Map page, bool filtered)
            {
                var lines = Lines(page);
                int n = filtered ? 2 : 3;
                Check(Equals(page["title"], "借阅清单") && lines.Length == 3 + n &&
                    lines[0] == "借阅清单" && lines[1] == "只看可借" && lines[2] == (filtered ? "共 2 种" : "共 3 种"),
                    "Wrong inventory document");
                var books = lines.Skip(3).Select(line => {
                    string[] cells = line.Split('|');
                    Check(cells.Length == 5 && cells[0] == "库存" && Catalog.ContainsKey(cells[1]) &&
                        cells[2] == Catalog[cells[1]][0] && cells[3] == Catalog[cells[1]][1] &&
                        cells[4].Length == 1 && cells[4][0] >= '0' && cells[4][0] <= '8', "Unexpected source row");
                    return new Book { City = cells[1], Title = cells[2], Keyword = cells[3], Count = cells[4][0] - '0' };
                }).ToArray();
                Check(books.Select(b => b.City).Distinct().Count() == n && books.Count(b => b.Count == 0) == n - 2 &&
                    books.Count(b => b.Count > 0 && b.Count <= 4) == 1 && books.Count(b => b.Count >= 5) == 1,
                    "Invalid stock distribution");
                return books;
            }

            private string Research(Session s)
            {
                stage = "inventory filter";
                var pages = s.Client.Tool("list_pages", s.Where);
                var allowed = ((object[])pages["pages"]).Cast<Map>().Single();
                Check(Equals(pages["current"], 1) && Equals(allowed["page"], 1) && Equals(allowed["site"], Offline),
                    "Unexpected page list");
                var first = s.Inspect();
                var all = Inventory(first, false);
                var filter = Control(first, "invoke", "只看可借", "toggle");
                Check(Equals(filter["value"], "false"), "Filter already active");
                Press(s, filter);
                var second = s.Inspect();
                var selected = Inventory(second, true);
                var active = Control(second, "invoke", "只看可借", "toggle");
                Check(Equals(active["value"], "true") && selected.All(b =>
                    all.Single(a => b.City == a.City).Count == b.Count), "Filter altered inventory");
                Console.WriteLine("Synthetic stock {0}", String.Join(", ", all.Select(b => b.City + "=" + b.Count)));

                stage = "offline document transition";
                var opened = s.Client.Tool("open_page", new { workspace_id = s.Id, page = 1 });
                Check(Equals(opened["opened"], true), "Navigation rejected");
                var shelf = s.Inspect();
                var rows = Lines(shelf);
                Check(Equals(shelf["title"], Shelf) && rows.Contains("全部书目 · 3 本") &&
                    !rows.Any(x => x.StartsWith("库存|", StringComparison.Ordinal)) &&
                    Catalog.All(pair => rows.Count(x => x == pair.Value[0]) == 1), "Shelf did not replace inventory");
                Denied(s.Client.Raw("invoke_control", new { workspace_id = s.Id, control_id = active["control_id"] }), "stale");
                Denied(s.Client.Raw("open_page", new { workspace_id = s.Id, page = 2 }), "scope");

                stage = "two catalog searches";
                var report = new List<string> { "城市书架 · 可借书目" };
                foreach (var book in selected.OrderByDescending(b => b.Count))
                {
                    var query = Control(s.Inspect(), "set_text", "城市或书名", "search");
                    Fill(s, query, book.City);
                    var typed = s.Inspect();
                    Check(Equals(Control(typed, "set_text", "城市或书名", "search")["value"], book.City),
                        "Query not reflected");
                    Press(s, Control(typed, "invoke", "查找", "button"));
                    var found = s.Inspect();
                    var readback = s.Client.Tool("read_page", s.Scan);
                    Check(Equals(found["title"], Shelf) && Equals(readback["title"], Shelf) &&
                        Equals(readback["site"], Offline) && Equals(readback["truncated"], false) &&
                        readback["nextOffset"] == null && Equals(readback["text"], found["text"]), "Readback drift");
                    string[] lines = Lines(readback);
                    int index = Array.FindIndex(lines, x => x == book.City);
                    Check(index > 0 && index + 2 < lines.Length && lines[index - 1] == "「" + book.City + "」的结果 · 1 本" &&
                        lines.Count(Catalog.ContainsKey) == 1 && lines[index + 1] == book.Title &&
                        lines[index + 2].Contains(book.Keyword) && lines[index + 2] == Catalog[book.City][2] &&
                        !Catalog.Where(p => p.Key != book.City).Any(p => lines.Contains(p.Value[0]) || lines.Contains(p.Value[2])),
                        "Ambiguous, stale or inconsistent search");
                    report.Add(lines[index] + " · 《" + lines[index + 1] + "》 · " + book.Count.ToString(CultureInfo.InvariantCulture) + " 本");
                    report.Add(lines[index + 2]);
                }
                report.Add("合计 " + selected.Sum(x => x.Count).ToString(CultureInfo.InvariantCulture) + " 本");
                string actual = String.Join("\r\n", report);
                // Derive expected content independently from the unfiltered sheet.
                var reference = new StringBuilder("城市书架 · 可借书目");
                foreach (var item in all.Where(a => a.Count != 0).OrderByDescending(a => a.Count))
                    reference.AppendFormat(CultureInfo.InvariantCulture, "\r\n{0} · 《{1}》 · {2} 本\r\n{3}",
                        item.City, Catalog[item.City][0], item.Count, Catalog[item.City][2]);
                reference.AppendFormat(CultureInfo.InvariantCulture, "\r\n合计 {0} 本", all.Sum(b => b.Count));
                Check(actual == reference.ToString() && actual.Length <= 200, "Report mismatch or clipping");
                s.LastControl = (string)Control(s.Inspect(), "set_text", "城市或书名", "search")["control_id"];
                var drop = s.Client.Tool("revoke_permission", new { workspace_id = s.Id, permission = "interact" });
                Check(Equals(drop["revoked"], "interact"), "Missing browser revocation");
                Denied(s.Client.Raw("set_control_text",
                    new { workspace_id = s.Id, control_id = s.LastControl, value = "禁止写入" }), "not_granted");
                Verify(s, BrowserGrant & ~Rights.Interact);
                Console.WriteLine("Two exact cross-checks, same offline URL, distinct inventory and shelf documents");
                return actual;
            }

            private static string Hash(byte[] data)
            {
                using (var sha = SHA256.Create())
                    return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
            }

            private AppEntry StageEditor(AgentFolder tree, byte[] archive)
            {
                stage = "pinned editor staging";
                using (var zip = new ZipArchive(new MemoryStream(archive, false), ZipArchiveMode.Read))
                foreach (string name in new[] { "AkelPad.exe", "akeledit.dll" })
                using (var input = zip.GetEntry(name).Open())
                using (var output = File.Open(Path.Combine(tree.Root, name), FileMode.CreateNew, FileAccess.Write))
                    input.CopyTo(output);
                string path = Path.Combine(tree.Root, "AkelPad.exe");
                document = Path.Combine(tree.Home, "shelf.txt");
                using (var file = new StreamWriter(File.Open(document, FileMode.CreateNew, FileAccess.Write), Wire.Utf8))
                    file.Write(Initial);
                using (var file = new StreamWriter(File.Open(Path.Combine(tree.Root, "AkelPad.ini"),
                    FileMode.CreateNew, FileAccess.Write), Encoding.Unicode))
                    file.Write("[Options]\r\nSaveSettings=2\r\nCmdLineBegin=/OpenFile(\"" + document + "\", 65001, 0)\r\n");
                ApplicationImage image;
                ApplicationChannel.CheckProgram(path, out image, true);
                var catalog = new AppLibrary(Path.Combine(tree.Root, "books.library"));
                catalog.Add(new AppEntry(Alias, path, image.Fingerprint));
                var entry = catalog.Lookup(Alias);
                Check(entry.Program == path && entry.Digest == image.Fingerprint, "Unpinned editor");
                return entry;
            }

            private byte[] Disk()
            {
                return AuthorizedFolder.SnapshotFile(document, new[] { "txt" }, 1024);
            }

            private static Map Field(Session s, string expected)
            {
                var view = s.Inspect();
                var field = Control(view, "set_text", null, "text");
                Check(Equals(view["title"], MainTitle) && Equals(field["value"], expected) &&
                    Equals(view["text"], expected + "\r\n"), "Unexpected native document");
                return field;
            }

            private static void OpenReadOnly(Session s, string expected)
            {
                Map window = null;
                WaitForEditor(() => {
                    var list = (object[])s.Client.Tool("list_app_windows", s.Where)["windows"];
                    if (list.Length != 1) return false;
                    window = (Map)list[0];
                    return Equals(window["primary_process"], true) && Equals(window["enabled"], true) &&
                        Equals(window["dialog"], false) && Equals(window["title"], MainTitle);
                }, "Missing unique editor window");
                s.Client.Tool("select_app_window", new { workspace_id = s.Id, window_id = window["window_id"] });
                var field = Field(s, expected);
                Denied(s.Client.Raw("set_control_text",
                    new { workspace_id = s.Id, control_id = field["control_id"], value = "禁止写入" }), "not_granted");
                Denied(s.Client.Raw("list_app_commands", s.Where), "not_granted");
                s.LastControl = (string)Field(s, expected)["control_id"];
            }

            private byte[] WriteReport(Session editor, Session browser, string result)
            {
                stage = "read-only editor";
                OpenReadOnly(editor, Initial);
                byte[] original = Disk();
                Check(original.SequenceEqual(Wire.Utf8.GetBytes(Initial)), "File changed before approval");
                string id = editor.Id;
                var c = editor.Client;
                stage = "editor amendment";
                int remaining = owner.State().PairSeconds;
                var request = c.Tool("request_access", new { mode = "application", workspace_id = id,
                    execution_mode = "independent", require_agent = true, permissions = Coordinator.Names(EditorGrant),
                    duration_minutes = Minutes, purpose = "填入核对后的离线书目并通过菜单保存" });
                string code = (string)request["code"];
                ExactRights(request, "previousPermissions", Rights.Read);
                ExactRights(request, "requestedPermissions", EditorGrant);
                Check(Equals(request["state"], "pending") && Equals(request["change"], "pending") &&
                    !request.ContainsKey("workspace_id") && codes.Add(code) && owner.State().Changing &&
                    owner.State().LocalId == editor.Local && owner.State().Space == editor.Task, "Wrong amendment");
                Denied(c.Raw("inspect_controls", editor.Scan), "awaiting_approval");
                Check(!owner.Revoke(browser.Code) && !owner.Revoke(editor.Code), "Stale code accepted");
                owner.Authorize(code, EditorGrant, false);
                editor.Code = code;
                Verify(editor, EditorGrant, true);
                Check(owner.State().PairSeconds <= remaining, "Duration extended");
                var old = new { workspace_id = id, control_id = editor.LastControl, value = "禁止写入" };
                Denied(c.Raw("set_control_text", old), "inspect_required");
                Field(editor, Initial);
                Denied(c.Raw("set_control_text",
                    new { workspace_id = id, control_id = browser.LastControl, value = "禁止写入" }), "stale");
                var current = Field(editor, Initial);
                Check(Disk().SequenceEqual(original), "Old capability wrote a file");

                stage = "editor text and save";
                Fill(editor, current, result);
                var buffer = editor.Inspect();
                Check(Equals(buffer["text"], result + "\r\n") &&
                    Equals(Control(buffer, "set_text", null, "text")["value"], result) &&
                    Disk().SequenceEqual(original), "Buffer and disk not independent");
                var commands = ((object[])c.Tool("list_app_commands", editor.Where)["commands"]).Cast<Map>();
                var save = commands.Single(row => Equals(row["shortcut"], "ctrl+s"));
                var queued = c.Tool("invoke_app_command", new { workspace_id = id, command_id = save["command_id"] });
                Check(Equals(queued["queued"], true) && Equals(queued["verified"], false), "Unexpected save receipt");
                stage = "independent disk verification";
                byte[] saved = null;
                var expected = Wire.Utf8.GetBytes(result);
                var withBom = Encoding.UTF8.GetPreamble().Concat(expected).ToArray();
                // Only retry the read. A delayed or ambiguous save must never be repeated.
                WaitForEditor(() => {
                    try { saved = Disk(); }
                    catch (FileGrantException) { return false; }
                    catch (IOException) { return false; }
                    return saved.SequenceEqual(expected) || saved.SequenceEqual(withBom);
                }, "Save never committed exact UTF-8");
                // The menu dispatch is asynchronous. The title can still bear
                // its modified marker for a short time after the write.
                WaitForEditor(() => Equals(editor.Inspect()["title"], MainTitle), "Save did not settle");
                Field(editor, result);
                Console.WriteLine("One menu save, independent disk match, bytes={0}, SHA256={1}", saved.Length, Hash(saved));
                return saved;
            }

            private void Deliver(byte[] archive, Session browser, string result)
            {
                stage = "isolated editor directory";
                var account = AgentIdentity.Load();
                string root;
                using (var tree = new AgentFolder(account.Sid, Guid.NewGuid(), Guid.NewGuid(), true))
                {
                    root = tree.Root;
                    try
                    {
                        var item = StageEditor(tree, archive);
                        using (var writer = new Client())
                        {
                            var edit = Start(writer, item, false, browser);
                            byte[] saved = WriteReport(edit, browser, result);
                            Finish(edit);
                            Check(Disk().SequenceEqual(saved), "Bytes changed on editor exit");
                            using (var reader = new Client())
                            {
                                var reopen = Start(reader, item, true, browser, edit);
                                stage = "read-only fresh process";
                                OpenReadOnly(reopen, result);
                                Check(Disk().SequenceEqual(saved), "Reopen rewrote disk");
                                Finish(reopen);
                                Check(Disk().SequenceEqual(saved), "Bytes changed on read-only exit");
                            }
                        }
                    }
                    finally
                    {
                        // Stop any failed task before disposing the staging tree.
                        owner.Stop("结束书目测试");
                        Check(!owner.State().CleanupFailed, "Unconfirmed task cleanup");
                    }
                    stage = "staging cleanup";
                }
                Check(!Directory.Exists(root), "Staging directory still present");
            }

            internal int Run()
            {
                Console.WriteLine("QA only: scripted approvals, offline Firefox and pinned AkelPad x64");
                try
                {
                    var archive = AuthorizedFolder.SnapshotFile(Environment.GetEnvironmentVariable("LIGHTSPACE_TEST_AKELPAD_ZIP"),
                        new[] { "zip" }, 64 * 1024 * 1024);
                    Check(Hash(archive) == Pin, "Unexpected AkelPad build");
                    Check(File.Exists(FirefoxTransport.Installed), "Firefox missing");
                    string result;
                    using (owner = new Coordinator())
                    using (server = new AccessServer(owner))
                    using (var client = new Client())
                    {
                        var browser = Start(client, null, false);
                        result = Research(browser);
                        Finish(browser);
                        // The editor directory does not exist until browser cleanup is confirmed.
                        Deliver(archive, browser, result);
                        stage = "final cleanup";
                    }
                    Console.WriteLine("Verified synthetic report:\r\n" + result);
                    Console.WriteLine("PASS serial QA only: browser, editor, read-only reopen, revoked clients and cleanup");
                    return 0;
                }
                catch (Assertion failed)
                {
                    Console.Error.WriteLine("FAIL serial QA at {0} ({1})", stage, failed.Message);
                    return 1;
                }
                catch (Exception error)
                {
                    // No exception text. A failed response can contain a pathname, ID or content.
                    Console.Error.WriteLine("FAIL serial QA at {0} ({1})", stage, error.GetType().Name);
                    return 1;
                }
            }
        }
    }
}
#endif
