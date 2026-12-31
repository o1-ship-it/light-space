using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // This suite never drives the input desktop and never imports a real user
    // file. The generated samples traverse the production connector and worker.
    internal static partial class LabTests
    {
        private const string Example = "教学楼,13\n图书馆,24\n宿舍楼,10";
        private const string Body = "# 观测值\n测点 | 平均延迟（ms）\n教学楼 | 13\n图书馆 | 24\n宿舍楼 | 10\n# 小结\n模拟测量完成。";
        private static readonly string Title = "课程实验记录";
        private static void Expect(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        private static void Denied(Map response, string code)
        {
            Expect(Equals(Wire.Field(response, "isError"), true), "Expected denial " + code);
            string text = (string)((Map)((object[])response["content"])[0])["text"];
            Expect(text.StartsWith(code + " "), "Wrong denial: " + text);
        }

        private static void Reject(Action action, string reason)
        {
            bool denied = false;
            try { action(); }
            catch (InvalidOperationException) { denied = true; }
            catch (ArgumentException) { denied = true; }
            Expect(denied, reason);
        }

        private static Options TaskFor(string engine, string format = null, byte[] body = null)
        {
            return new Options { Kind = SpaceKind.Lab, Engine = engine, UseAgent = true,
                MaterialFormat = format, MaterialBytes = body };
        }

        private static void Closed(Coordinator owner, Workspace t)
        {
            owner.Stop("实验室测试结束", t);
            var s = owner.State();
            Expect(!s.CleanupFailed && s.Space == null && s.Code == null && !t.Valid &&
                t.Lab.Pending == null && t.Lab.Reports.Length == 0, "Incomplete Lab shutdown");
        }

        private static LabResult Run(Coordinator owner, Workspace t, string code, string input = "")
        {
            return owner.RunProgram(t, new LabProgram(code, input), false);
        }

        private static void Compiler(string engine, string code)
        {
            if (LabSpec.Missing(engine) != null)
            {
                if (engine == "java") { Console.WriteLine("SKIP JDK 21 not installed"); return; }
                throw new InvalidOperationException(LabSpec.Missing(engine));
            }
            using (var owner = new Coordinator())
            {
                var sw = Stopwatch.StartNew();
                owner.Start(TaskFor(engine));
                long started = sw.ElapsedMilliseconds;
                var t = owner.State().Space;
                Expect(t.IsAgent && t.Engine == engine && t.Lab.Valid && t.PageCount == 1, "Wrong engine");
                var broken = Run(owner, t, "this is not valid source!");
                Expect(broken.Phase == "compile" && broken.State == "error" && broken.Exit != 0 &&
                    broken.Output.Length == 0 && broken.Diagnostics.Length > 0 &&
                    broken.Diagnostics.IndexOf("LightSpace-Task-", StringComparison.OrdinalIgnoreCase) < 0,
                    engine + " failed compilation did not produce safe diagnostics");
                var run = Run(owner, t, code, "6\n");
                Expect(run.Phase == "run" && run.State == "ok" && run.Output.Trim() == "42", engine + " failed: " + run.Display);
                string unicode = engine == "cpp" ? "#include <iostream>\n#include <string>\nint main(){std::string s;std::cin>>s;std::cout<<\"你好\"<<s;}" :
                    engine == "c" ? "#include <stdio.h>\nint main(void){char s[64];if(scanf(\"%63s\",s)!=1)return 1;printf(\"你好%s\",s);return 0;}" :
                    engine == "java" ? "public class Main{public static void main(String[] a){System.out.println(\"你好\"+new java.util.Scanner(System.in).nextLine());}}" :
                    "class Echo{public static void Main(){System.Console.WriteLine(\"你好\"+System.Console.ReadLine());}}";
                var echo = Run(owner,t,unicode,"轻境\n");
                Expect(echo.State == "ok" && echo.Output.Trim() == "你好轻境", engine + " Unicode: " + echo.Display);
                Closed(owner, t);
                Console.WriteLine("PASS {0}: bad source rejected, stdin 6 -> 42, Chinese I/O, startup {1} ms, compile + run {2} ms",
                    engine, started, run.Milliseconds);
            }
        }

        private static void LocalSafety(Coordinator owner, Workspace t)
        {
#if LIGHTSPACE_CHECKS
            // This one agent has already unpacked the authentic kit. Delay a
            // positive manager answer until the worker's own clock must refuse it.
            const string marker = "with open('python-running.txt','w') as f: f.write('ready')\nprint(42)";
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic;
            var agent = (AgentChannel)typeof(LabTask).GetField("channel", flags).GetValue(t.Lab);
            var folder = (AgentFolder)typeof(AgentChannel).GetField("folder", flags).GetValue(agent);
            var stale = new Map { { "op", "run" }, { "code", "print(42)" }, { "stdin", "" } };
            foreach (string malformed in new[] { null, "0", "-1", "9223372036854775807" })
            {
                if (malformed != null) stale["deadline"] = malformed;
                var reply = agent.Call(stale, CancellationToken.None);
                AgentProtocol.Keys(reply, "ok", "error");
                Expect(Equals(reply["ok"], false) && Equals(reply["error"], "operation"),
                    "Legacy or malformed Python deadline was accepted");
            }
            int writes = 0, errors = 0;
            using (var observer = new FileSystemWatcher(Path.Combine(folder.Home, "Temp"), "python-running.txt"))
            {
                observer.IncludeSubdirectories = true;
                observer.NotifyFilter = NotifyFilters.FileName;
                observer.Created += delegate { Interlocked.Increment(ref writes); };
                observer.Error += delegate { Interlocked.Increment(ref errors); };
                observer.EnableRaisingEvents = true;
                bool delayed = false, resumed = false, refused = false;
                var launch = new PythonLaunch(Stopwatch.GetTimestamp(), 2000, () => true);
                launch.TestBoundary = phase => {
                    if (phase == "permitted")
                        delayed = SpinWait.SpinUntil(() => Stopwatch.GetTimestamp() >= launch.Deadline, 3500);
                    if (phase == "resumed") resumed = true;
                };
                try { t.Lab.Run(new LabProgram(marker, ""), false, CancellationToken.None, launch); }
                catch (OperationCanceledException) { refused = launch.Cancellation.Contains("Python 未启动"); }
                Expect(delayed && refused && !resumed && t.Valid && Volatile.Read(ref writes) == 0,
                    "Worker resumed Python after its deadline");
                Expect(Run(owner, t, marker).Output.Trim() == "42" &&
                    SpinWait.SpinUntil(() => Volatile.Read(ref writes) == 1, 2000) && Volatile.Read(ref errors) == 0,
                    "Missing marker control or invalid lab channel after refusal");
            }
            Console.WriteLine("PASS late permission: no resume or marker, next run in same lab wrote marker and returned 42");
#endif
            const string check = "import ctypes as c, os, pathlib, sys\n" +
                "name=c.create_unicode_buffer(200)\nsize=c.c_ulong(200)\n" +
                "assert c.windll.advapi32.GetUserNameW(name,c.byref(size))\n" +
                "assert name.value.lower()=='lightspaceagent'\n" +
                "assert 'LIGHTSPACE_TEST_SECRET' not in os.environ and sys.flags.isolated\n" +
                "assert pathlib.Path('material.txt').read_text('utf8').startswith('教学楼')\n" +
                "try:open(pathlib.Path(sys.executable).parent/'test-new.txt','w')\n" +
                "except PermissionError:pass\nelse:raise RuntimeError('writable runtime')\n" +
                "pathlib.Path('one-run.txt').write_text('fixture')\nos.chmod('one-run.txt',0o444)\n" +
                "print('IDENTITY_OK', pathlib.Path.cwd().name)\n";
            string previous = Environment.GetEnvironmentVariable("LIGHTSPACE_TEST_SECRET");
            var who = Run(owner, t, check);
            string identity = who.Output.Trim();
            Guid previousJob;
            Expect(who.State == "ok" && identity.StartsWith("IDENTITY_OK job-") &&
                Guid.TryParseExact(identity.Substring("IDENTITY_OK job-".Length), "N", out previousJob),
                "Wrong child identity or permissions " + who.Display);
            Expect(previous == "mock-secret", "Fixture error");
            const string probe = "from pathlib import Path\nassert not Path('one-run.txt').exists()\n" +
                "prior = Path.cwd().parent / input() / 'one-run.txt'\n" +
                "assert prior.parent.name not in [p.name for p in Path.cwd().parent.iterdir()]\n" +
                "try: prior.read_bytes()\nexcept (PermissionError,FileNotFoundError): pass\n" +
                "else: raise RuntimeError('previous run was readable')\nprint(input())";
            var clean = Run(owner, t, probe, identity.Substring("IDENTITY_OK ".Length) + "\n中文正常\n");
            Expect(clean.Output.Trim() == "中文正常" && clean.State == "ok", "Scratch reused or Unicode broken");
            var fatal = Run(owner, t, "raise ValueError('fixture-failure')");
            Expect(fatal.State == "error" && fatal.Exit != 0 && fatal.Errors.Contains("fixture-failure") &&
                !fatal.Errors.Contains("LightSpace-Task-"), "Incorrect stderr");
            var flood = Run(owner, t, "print('x'*160000)");
            Expect(flood.State == "output_limit" && flood.Output.Length <= 65536, "Unbounded output");
            var disk = Run(owner, t, "with open('generated.bin','wb') as f:\n for i in range(34): f.write(b'a'*(1024*1024))");
            Expect(disk.State == "write_limit", "Job write budget not enforced");
            var timeout = Run(owner, t, "import time\ntime.sleep(15)");
            Expect(timeout.State == "timeout" && timeout.Milliseconds < 9000 && t.Valid, "Run did not time out");
            var stats = Run(owner, t, LabView.NetworkSource(), LabView.ExampleRecords);
            Expect(stats.State == "ok" && stats.Output.Contains("PC | 4 | 4 | 0.0% | 8 | 10 | 12") &&
                stats.Output.Contains("IOS | 5 | 4 | 20.0% | 10 | 13 | 16") &&
                stats.Output.Contains("VRP | 5 | 5 | 0.0% | 20 | 24 | 28"), "Offline course example failed: " + stats.Display);
            var gaps = Run(owner,t,LabView.NetworkSource(),"Packets: Sent = 2, Received = 0, Lost = 2");
            var wrong = Run(owner,t,LabView.NetworkSource(),"Packets: Sent = 2, Received = 3");
            Expect(gaps.State == "ok" && gaps.Output.Contains("100.0% | — | — | —") && wrong.State == "error",
                "Missing measurements or inconsistent counts were misread");
            var table = t.Lab.Prepare("xlsx","模拟网络实验",stats.Output,false,CancellationToken.None);
            Expect(table.Preview.Contains("VRP | 5 | 5") && table.Preview.Contains("20.0%"), "Offline summary to Excel failed");
            Console.WriteLine("PASS simulated PC / IOS / VRP summaries to XLSX, missing latency and contradictory counts");
            Console.WriteLine("PASS verified child LightSpaceAgent, no inherited secret, read-only runtime, fresh scratch, UTF-8, errors, write/output limits and timeout");
        }

        private static Map Apply(Client client)
        {
            return client.Tool("request_access", new { mode = "lab", purpose = "联调模拟实验", require_agent = true,
                duration_minutes = 4, permissions = new[] { "read", "execute", "write" } });
        }

        private static object Source(Workspace t, string code)
        {
            return new { workspace_id = t.Id, language = "python", code = code, stdin = "6\n" };
        }

        private static Task<bool> AwaitCancellation(Coordinator owner, Workspace t, LabProgram item, bool remote)
        {
            var task = Task.Run(() =>
            {
                try { owner.RunProgram(t, item, remote); return false; }
                catch (InvalidOperationException) { return true; }
            });
            Expect(SpinWait.SpinUntil(() => owner.RunningProgram(t), 2000), "Program never started");
            Thread.Sleep(300);
            return task;
        }

        private static void Exercise(Coordinator owner, Workspace t, Client client)
        {
            var pending = Apply(client);
            string code = (string)pending["code"];
            Expect(!pending.ContainsKey("workspace_id"), "Pre-approval workspace ID leak");
            string sample = "print('check-code',int(input())*7)";
            Denied(client.Raw("submit_program", Source(t,sample)), "awaiting_approval");
            Reject(() => owner.Authorize(code, Rights.Execute, false), "Missing linked read approval");
            owner.Authorize(code, Rights.Read, false);
            Denied(client.Raw("submit_program", Source(t,sample)), "not_granted");
            Denied(client.Raw("capture_workspace", new { workspace_id = t.Id }), "not_granted");
            Denied(client.Raw("create_report", new { workspace_id = t.Id, format = "docx", title = Title, text = Body }), "not_granted");
            var all = Rights.Read | Rights.Write | Rights.Execute;
            owner.Authorize(code, all, false);
            Map state = client.Tool("get_workspace_status", new { });
            Expect(Equals(state["mode"], "lab") && Equals(state["executionIdentity"], "light_space_agent") &&
                Equals(state["engine"], "python") && Equals(state["workspace_id"], t.Id), "Wrong lab status");
            var res = client.Tool("list_authorized_resources", new { workspace_id = t.Id });
            Expect(!Wire.Encode(res).Contains("LightSpace-Task-") &&
                Equals(((Map)res["resources"])["execution"], "manual_approval_per_submission"), "Unsafe resources");
            var material = client.Tool("read_lab_input", new { workspace_id = t.Id, offset = 0 });
            Expect(((string)material["text"]).Contains("图书馆 | 24"), "CSV was not read");
            Denied(client.Raw("read_lab_input", new { workspace_id = t.Id, offset = 4000 }), "invalid_offset");
            Denied(client.Raw("submit_program", new { workspace_id = t.Id, language = "java", code = "x", stdin = "" }), "language_mismatch");
            var old = t.Lab.Latest;
            var first = client.Tool("submit_program", Source(t, sample));
            var item = t.Lab.Pending;
            Expect(Equals(first["state"], "awaiting_review") && item != null && item.Code == sample &&
                item.Stdin == "6\n" && item.Id == (string)first["run_id"] && old == t.Lab.Latest, "Missing review gate");
            Denied(client.Raw("submit_program", Source(t,"print(1)")), "review_pending");
            Expect(item == t.Lab.Pending && old == t.Lab.Latest, "Approval target changed");
            owner.RejectProgram(t, item);
            Expect(Equals(client.Tool("get_run_result", new { workspace_id = t.Id, run_id = item.Id })["state"], "rejected"),
                "Rejection not reported");
            client.Tool("submit_program", Source(t, sample));
            Reject(() => owner.RunProgram(t, item, true), "Stale approval accepted");
            var current = t.Lab.Pending;
            owner.RunProgram(t, current, true);
            var result = client.Tool("get_run_result", new { workspace_id = t.Id, run_id = current.Id });
            Expect(Equals(result["state"], "ok") && ((string)result["stdout"]).Trim() == "check-code 42", "Approved result wrong");
            Reject(() => owner.RunProgram(t, current, true), "Repeat approval accepted");
            owner.Pause(true);
            owner.Pause(false);
            Denied(client.Raw("get_run_result", new { workspace_id = t.Id, run_id = current.Id }), "expired_run");
            client.Tool("submit_program", Source(t, sample));
            current = t.Lab.Pending;
            owner.Authorize(code, all, false);
            Reject(() => owner.RunProgram(t, current, true), "Approval reused after permission change");
            const string slow = "import time\ntime.sleep(12)\nprint('must not return')";
            client.Tool("submit_program", Source(t,slow));
            current = t.Lab.Pending;
            var wait = AwaitCancellation(owner,t,current,true);
            Expect(Equals(client.Tool("get_run_result", new { workspace_id = t.Id, run_id = current.Id })["state"], "running"),
                "Running status wrong");
            client.Tool("revoke_permission", new { workspace_id = t.Id, permission = "read" });
            Expect(wait.Wait(2800) && wait.Result && t.Valid && !owner.State().Busy &&
                owner.State().Rights == Rights.Write, "Read revocation did not cancel a running submission");
            owner.Authorize(code, all, false);
            Denied(client.Raw("get_run_result", new { workspace_id = t.Id, run_id = current.Id }), "expired_run");
            client.Tool("submit_program", Source(t,slow));
            wait = AwaitCancellation(owner,t,t.Lab.Pending,true);
            owner.Pause(true);
            Expect(wait.Wait(2800) && wait.Result && t.Valid, "Pause failed to cancel assistant program");
            owner.Pause(false);
            wait = AwaitCancellation(owner,t,new LabProgram(slow,""),false);
            owner.CancelProgram(t);
            Expect(wait.Wait(2800) && wait.Result && t.Valid, "Local cancel failed");
            Expect(Run(owner,t,"print(42)").Output.Trim() == "42", "Workspace unavailable after cancel");
            Console.WriteLine("PASS stdio MCP: explicit lab grant, per-source approval, denial, stale ID, cancellation, pause and linked revoke");
        }

        private static Dictionary<string, byte[]> Reports(Workspace t, Client client)
        {
            var created = new Dictionary<string, byte[]>();
            foreach (string fmt in LabSpec.Formats)
            {
                var response = client.Tool("create_report", new { workspace_id = t.Id, format = fmt, title = Title, text = Body });
                var item = t.Lab.Reports.Last();
                Expect(Equals(response["state"], "staged") && Equals(response["saved"], false) && !response.ContainsKey("data") &&
                    item.Format == fmt && item.Assistant && item.Preview.Contains("图书馆") && item.Preview.Contains("24") &&
                    item.Preview.Contains(Title) && !item.Truncated, "Incorrect round trip " + fmt);
                created.Add(fmt, item.Bytes);
                Console.WriteLine("PASS staged {0}, {1} bytes, independently parsed Chinese title, table and result", fmt, item.Bytes.Length);
            }
            var literal = t.Lab.Prepare("xlsx", "=1+1", "列 | 值\n名称 | =2+2\n示例 | 0027\n{=1+1}", false, CancellationToken.None);
            using (var zip = new ZipArchive(new MemoryStream(literal.Bytes)))
            using (var sheet = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml").Open()))
            {
                string xml = sheet.ReadToEnd();
                Expect(!xml.Contains("<f>") && !xml.Contains("<f ") && literal.Preview.Contains("=2+2") &&
                    literal.Preview.Contains("0027"), "Excel formula or text conversion");
            }
            for (int n = 0; n < 2; n++) t.Lab.Add(literal);
            Denied(client.Raw("create_report", new { workspace_id = t.Id, format = "pdf", title = Title, text = Body }), "operation_failed");
            Expect(t.Lab.Reports.Length == 6 && t.Lab.Reports[0].Bytes == created["docx"], "Unreviewed output overwritten");
            t.Lab.Remove(literal);
            Console.WriteLine("PASS spreadsheet literal cells and pending output quota");
            return created;
        }

        private static void Inputs(Dictionary<string, byte[]> created)
        {
            foreach (var file in created)
            {
                using (var ws = new Workspace(TaskFor("documents",file.Key,file.Value)))
                {
                    Expect(ws.Lab.Material.Contains("图书馆") && ws.Lab.Material.Contains("24") && !ws.Lab.Truncated &&
                        (ws.Available & Rights.Execute) == 0 && ws.Required("submit_program") == Rights.None,
                        "Unsafe document-only task " + file.Key);
                    Reject(() => ws.Lab.Run(new LabProgram("print(1)", ""), false, CancellationToken.None), "Document task ran code");
                }
            }
            // Exercise the largest supported picker import end to end, including
            // the base64 handoff. A surrogate pair straddles the first MCP page.
            var atLimit = Wire.Utf8.GetBytes(new string('a',7999) + "\U0001F4DA" + new string('b', LabSpec.InputBytes - 8003));
            using (var ws = new Workspace(TaskFor("documents","txt",atLimit)))
            {
                Expect(ws.Lab.Truncated && ws.Lab.Material.Length == 60001, "Missing truncation notice");
                Expect(ws.Lab.Read(8000) is ToolFailure && !(ws.Lab.Read(7999) is ToolFailure) &&
                    Wire.Encode(ws.Lab.Read(0)).Contains("7999"), "Incomplete UTF-16 input page");
                Console.WriteLine("PASS 5 MiB input, truncation, Unicode page boundary");
            }
            Reject(() => { using (var x = new Workspace(TaskFor("documents","txt",new byte[LabSpec.InputBytes + 1]))) {} },
                "Oversized material accepted");
            Reject(() => { using (var x = new Workspace(TaskFor("documents","pdf",new byte[256]))) {} }, "Invalid PDF accepted");
            var sample = new MemoryStream();
            using (var zip = new ZipArchive(sample,ZipArchiveMode.Create,true))
                using (var writer = new StreamWriter(zip.CreateEntry("word/vbaProject.bin").Open())) writer.Write("inert-fixture");
            Reject(() => { using (var x = new Workspace(TaskFor("documents","docx",sample.ToArray()))) {} }, "Unsupported embedded entry accepted");
            Console.WriteLine("PASS reimport all four formats, no execution in documents, truncation flag, reject corrupt and unsupported files");
        }

        private static void Protocol()
        {
            var valid = new Map { { "purpose", "学习" }, { "mode", "lab" }, { "duration_minutes", 1 },
                { "permissions", new object[] { "read", "execute" } }, { "require_agent", true } };
            Expect(Operation.Valid("request_access", valid), "Valid lab proposal refused");
            valid["require_agent"] = false;
            Expect(!Operation.Valid("request_access", valid), "Missing independent account");
            valid["require_agent"] = true;
            valid["mode"] = "note";
            Expect(!Operation.Valid("request_access", valid), "Wrong scope");
            valid["mode"] = "lab";
            valid["permissions"] = new object[] { "execute" };
            Expect(!Operation.Valid("request_access", valid), "Missing read");
            var program = new Map { { "workspace_id", "test" }, { "language", "python" }, { "code", "print(123)" }, { "stdin", "" } };
            Expect(Operation.Valid("submit_program", program), "Valid source refused");
            foreach (string key in new[] { "path", "argv", "command", "approved", "env", "file", "program" })
            {
                program[key] = "arbitrary";
                Expect(!Operation.Valid("submit_program", program), "Unexpected field " + key);
                program.Remove(key);
            }
            program["language"] = "shell";
            Expect(!Operation.Valid("submit_program", program), "Arbitrary engine accepted");
            program["language"] = "python";
            foreach (string text in new[] { "\u202eprint(1)", "test\0more", new string('a',32769), " ", "a\u2028b" })
            {
                program["code"] = text;
                Expect(!Operation.Valid("submit_program",program), "Unsafe source accepted");
            }
            var user = TaskFor("python");
            user.UseAgent = false;
            Reject(() => { using (var x = new Workspace(user)) {} }, "Current-account fallback");
            var wrong = TaskFor("python");
            wrong.Folder = "fixture";
            Reject(() => { using (var x = new Workspace(wrong)) {} }, "Mixed scopes");
            var data = TaskFor("documents","exe",new byte[100]);
            Reject(() => { using (var x = new Workspace(data)) {} }, "Arbitrary file extension");
            Console.WriteLine("PASS lab schema, language/task boundary, no raw paths, commands, ambient grants or hidden control characters");
        }

        internal static int RunAll()
        {
            Protocol();
            CheckLocalFiles();
            Dictionary<string, byte[]> created;
            using (var owner = new Coordinator())
            using (var server = new AccessServer(owner))
            {
                Expect(SpinWait.SpinUntil(() => server.Available, 3000), "Test pipe unavailable");
                string previous = Environment.GetEnvironmentVariable("LIGHTSPACE_TEST_SECRET");
                Environment.SetEnvironmentVariable("LIGHTSPACE_TEST_SECRET", "mock-secret");
                try
                {
                    owner.Start(TaskFor("python", "csv", Wire.Utf8.GetBytes(Example)));
                    LocalSafety(owner, owner.State().Space);
                    DocumentBoundaries(owner.State().Space);
                }
                finally { Environment.SetEnvironmentVariable("LIGHTSPACE_TEST_SECRET", previous); }
                var t = owner.State().Space;
                using (var client = new Client())
                {
                    Expect(client.ToolCount == 35, "Wrong catalog size");
                    Exercise(owner, t, client);
                    created = Reports(t, client);
                    client.Tool("submit_program", Source(t,"print('private-source')"));
                    client.Tool("revoke_permission", new { workspace_id = t.Id, permission = "all" });
                    Expect(t.Lab.Pending == null && t.Valid && t.Lab.Reports.Length == 4, "Bad disconnect semantics");
                }
                string audit = String.Join("\n", owner.History());
                Expect(!audit.Contains("check-code") && !audit.Contains("private-source") && !audit.Contains("图书馆") &&
                    !audit.Contains("mock-secret") && !audit.Contains(Title), "Private content in log");
                var run = AwaitCancellation(owner, t, new LabProgram("import time\ntime.sleep(12)", ""), false);
                Closed(owner,t);
                Expect(run.Wait(2500) && run.Result, "Running job survived emergency stop");
                Console.WriteLine("PASS disconnect removed pending request, local reports retained, redacted history, stop during execution");
            }
            Compiler("cpp","#include <iostream>\nint main(){int a;std::cin>>a;std::cout<<a*7;}");
            Compiler("c","#include <stdio.h>\nint main(void){int a;scanf(\"%d\",&a);printf(\"%d\",a*7);return 0;}");
            Compiler("java","public class Main{public static void main(String[] argv){System.out.println(new java.util.Scanner(System.in).nextInt()*7);}}");
            Compiler("csharp","class MainClass{public static void Main(){System.Console.WriteLine(int.Parse(System.Console.ReadLine())*7);}}");
            Inputs(created);
            Console.WriteLine("PASS complete LightSpaceAgent Lab suite");
            return 0;
        }
    }
}
