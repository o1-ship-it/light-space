using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal static partial class PermissionTests
    {
        private static string EditorButton(Map page, string label)
        {
            var hit=((object[])page["controls"]).Cast<Map>().Single(x=>Equals(x["name"],label));
            return (string)hit["control_id"];
        }

        private static void ReviewMustFail(Action action)
        {
            try { action(); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Stale or unauthorized review ran");
        }

        private static void CheckProjectSchema(string path,string digest)
        {
            ReviewMustFail(()=>Workspace.ProjectProgram("# coding: latin-1\nprint(1)",""));
            ReviewMustFail(()=>Workspace.ProjectProgram("#! python\n# coding=gbk\nprint(2)",""));
            Check(Workspace.ProjectProgram("# coding: UTF-8\nprint(3)","").Code.EndsWith("print(3)"),"UTF-8 code refused");
            string id=Guid.NewGuid().ToString("N");
            var request = new Map { {"workspace_id",id},{"mode","application"},{"permissions",new object[]{"read","execute"}},
                {"purpose","核对练习输出"},{"duration_minutes",3},{"execution_mode","independent"},{"require_agent",true} };
            var saved = new Map { {"workspace_id",id},{"language","python"},{"saved",true} };
            Check(Operation.Valid("request_access",request) && Operation.Valid("submit_program",saved),"Missing exercise schema");
            foreach(string field in new[] {"code","stdin","path","argv","command","control_id"})
            {
                var changed=new Map(saved); changed[field]="";
                Check(!Operation.Valid("submit_program",changed),"Mixed source and saved program");
            }
            foreach(object value in new object[]{false,1,null,"true"})
            {
                saved["saved"]=value;
                Check(!Operation.Valid("submit_program",saved),"Bad saved flag");
            }
            saved["saved"]=true;
            saved["language"]="c";
            Check(!Operation.Valid("submit_program",saved),"Wrong project language");
            foreach(string field in new[] {"workspace_id","execution_mode","require_agent"})
            {
                var changed=new Map(request);
                changed.Remove(field);
                Check(!Operation.Valid("request_access",changed),"Unbound execution request");
            }
            foreach(string other in new[] {"keyboard","menu","press","pointer","write","navigate"})
            {
                request["permissions"]=new object[]{"read","interact","execute",other};
                Check(!Operation.Valid("request_access",request),"Mixed execution scope");
            }
            request["permissions"]=new object[]{"read","execute"};
            request["require_agent"]=false;
            request["execution_mode"]="current_user";
            Check(!Operation.Valid("request_access",request),"Current-user execution accepted");
            request.Remove("workspace_id");
            request["app_name"]="QA 双文件";
            request["prepare"]=true;
            request["permissions"]=new object[]{"read"};
            var app=new AppEntry("QA 双文件",path,digest,pythonProject:true);
            ReviewMustFail(()=>app.Launch(new Proposal(request)));
            Check(app.IndependentOnly && app.Offer(false).StartsWith("仅限独立账户") &&
                new AppEntry("QA Qt",path,digest,widgets:5).IndependentOnly &&
                new AppEntry("QA 托管",path,digest,draw:true).IndependentOnly,"Incompatible named quick launch");
            request["require_agent"]=true;
            request["execution_mode"]="independent";
            string scope=app.Offer(true);
            Check(scope.StartsWith("main.py 和 input.txt · 运行另审") && scope.Contains("任务结束清除") &&
                !scope.Contains("LightSpace.txt") && app.Launch(new Proposal(request)).PythonProject,"Project scope");
            var plain=new AppEntry("QA 双文件",path,digest);
            scope=plain.Offer(true);
            Check(!plain.IndependentOnly && scope.StartsWith("仅 LightSpace.txt") && !scope.Contains("main.py") &&
                !scope.Contains("input.txt") && !plain.Launch(new Proposal(request)).PythonProject,"Document scope");
            string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"vscode-library-"+id);
            Directory.CreateDirectory(root);
            string file=Path.Combine(root,"apps.v1");
            try
            {
                var library=new AppLibrary(file);
                library.Add(app);
                library.Add(new AppEntry("QA 原模式",path,digest));
                Check(library.Lookup("QA 双文件").PythonProject && !library.Lookup("QA 原模式").PythonProject,
                    "Lost project choice");
                bool denied=false;
                try { library.Add(new AppEntry("QA 冲突",path,digest,draw:true,pythonProject:true)); }
                catch (InvalidDataException) { denied=true; }
                Check(denied && library.Entries().Count==2,"Invalid settings persisted");
            }
            finally { if (File.Exists(file)) File.Delete(file); Directory.Delete(root); }
            Console.WriteLine("PASS project: strict schema, explicit independent amendment, pinned local application choices");
        }

        private static string WaitForPython(Coordinator owner,AgentFolder editor)
        {
            string root=null;
            Check(SpinWait.SpinUntil(delegate {
                var running=owner.TestRunner;
                if(running==null) return false;
                var channel=Field<AgentChannel>(running,"channel");
                var folder=Field<AgentFolder>(channel,"folder");
                var process=Field<AgentProcess>(channel,"worker");
                if (folder.Root==editor.Root || !running.Valid || process.Count<2) return false;
                foreach(string candidate in Directory.GetDirectories(Path.Combine(folder.Home,"Temp"),"job-*"))
                {
                    Guid key;
                    if (!Guid.TryParseExact(Path.GetFileName(candidate).Substring(4),"N",out key) ||
                        (File.GetAttributes(candidate)&FileAttributes.ReparsePoint)!=0) continue;
                    string signal=Path.Combine(candidate,"python-running.txt");
                    if (!File.Exists(signal)) continue;
                    try
                    {
                        if ((File.GetAttributes(signal)&FileAttributes.ReparsePoint)==0 &&
                            File.ReadAllText(signal)=="ready") { root=folder.Root; return true; }
                    }
                    catch(IOException) { }
                }
                return false;
            },16000),"Python never wrote the in-run marker");
            Console.WriteLine("PASS Python live marker inside the separate temporary job, at least two active processes");
            return root;
        }

#if LIGHTSPACE_CHECKS
        // The callback runs in the manager's pipe exchange. Hold the coordinator
        // lock through an injected expiry, so the 500 ms monitor cannot rescue it.
        private static void BeforePython(Coordinator owner, Workspace task, AgentFolder editor,
            LabProgram proposal, string scenario, Action change)
        {
            string temporary = null, failure = "";
            bool suspended = false, permitted = false, resumed = false, held = false;
            var gate = Field<object>(owner, "gate");
            owner.TestPythonBoundary = phase =>
            {
                if (phase == "permitted") permitted = true;
                if (phase == "resumed") resumed = true;
                if (phase != "suspended") return;
                var runner = owner.TestRunner;
                var channel = Field<AgentChannel>(runner, "channel");
                var folder = Field<AgentFolder>(channel, "folder");
                var worker = Field<AgentProcess>(channel, "worker");
                var scratch = Directory.GetDirectories(Path.Combine(folder.Home, "Temp"), "job-*").Single();
                Guid id;
                Check(folder.Root != editor.Root && runner.Valid && worker.Count >= 2 &&
                    Guid.TryParseExact(Path.GetFileName(scratch).Substring(4), "N", out id) &&
                    (File.GetAttributes(scratch) & FileAttributes.ReparsePoint) == 0 &&
                    !File.Exists(Path.Combine(scratch, "python-running.txt")), "Unexpected pre-resume state");
                temporary = folder.Root;
                if (scenario == "expiry") Monitor.Enter(gate, ref held);
                change();
                suspended = true;
            };
            try
            {
                try { owner.RunProgram(task, proposal, true); }
                catch (InvalidOperationException error) { failure = error.Message; }
                Check(suspended && !permitted && !resumed && failure.Contains("Python 未启动") &&
                    failure.Contains("结果未交付") && !owner.State().CleanupFailed && !owner.State().Busy &&
                    !Directory.Exists(temporary) && task.Valid && task.Programs.Latest == null &&
                    task.Programs.Pending == null, "Pre-resume " + scenario + " was not enforced");
                if (held) Check(owner.State().Approved && owner.State().PairSeconds == 0 &&
                    owner.State().Seconds > 0, "Expiry was not isolated from the periodic monitor");
            }
            finally
            {
                owner.TestPythonBoundary = null;
                if (held) Monitor.Exit(gate);
            }
            ReviewMustFail(() => owner.RunProgram(task, proposal, true));
            Console.WriteLine("PASS Python suspended child: " + scenario +
                ", no marker while suspended, no resume permission or receipt, runner removed, editor retained");
        }
#endif

        // Product processes, actual documents, stdio, editor, and Python.
        // Local decisions are scripted, not evidence of human approval.
        internal static int ProjectTask()
        {
            string path=Environment.GetEnvironmentVariable("LIGHTSPACE_TEST_CODE");
            string digest=Environment.GetEnvironmentVariable("LIGHTSPACE_TEST_CODE_SHA256");
            Check(CodeDocument.IsCode(path) && !ApplicationChannel.Running(path),"Need a dedicated idle VS Code");
            using(var file=File.OpenRead(ApplicationChannel.CheckProgram(path)))
                Check(ApplicationJob.Digest(file)==digest,"Unexpected editor image");
            CheckProjectSchema(path,digest);
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            long advance = 0;
            using(var owner=new Coordinator(() => elapsed.ElapsedMilliseconds + Interlocked.Read(ref advance)))
            using(var server=new AccessServer(owner))
            using(var client=new Client())
            {
                Check(SpinWait.SpinUntil(()=>server.Available,3000),"Unavailable pipe");
                var pending=client.Tool("request_access",new {mode="application",execution_mode="independent",
                    require_agent=true,prepare=true,app_name="QA 双文件",permissions=new[]{"read"},
                    duration_minutes=6,purpose="在临时练习中统计模拟延迟"});
                var entry=new AppEntry("QA 双文件",path,digest,pythonProject:true);
                owner.Start(entry.Launch(owner.State().Request),(string)pending["code"]);
                var task=owner.State().Space;
                var status=client.Tool("get_workspace_status",new {mode="application"});
                string id=task.Id;
                Check(task.PythonProject && task.Lab==null && task.Valid && Equals(status["executionIdentity"],"light_space_agent") &&
                    Equals(status["workspace_id"],id) && Equals(status["engine"],"vscode_python") &&
                    task.Available==(Rights.View|Rights.Read|Rights.Interact|Rights.Stop|Rights.Execute),"Project identity/scope error");
                var channel=Field<AgentChannel>(Field<ILiveSurface>(task,"live"),"channel");
                var folder=Field<AgentFolder>(channel,"folder");
                var target=Path.Combine(folder.Home,"main.py");
                var inputFile=Path.Combine(folder.Home,"input.txt");
                var submit=new {workspace_id=id,language="python",saved=true};
                const string wrong="samples = input().split()\nnumbers = [int(s) for s in samples]\nprint(sum(numbers) / len(numbers))";
                const string source="samples = input().split()\nnumbers = [int(s) for s in samples if s != 'timeout']\n"+
                    "print('received=%d lost=%d mean_ms=%.2f max_ms=%d' % (len(numbers), len(samples)-len(numbers),\n"+
                    "      sum(numbers) / len(numbers), max(numbers)))";
                const string sample="12 18 timeout 21 35\n";
                const string additional="7 timeout timeout 11 17\n";
                Func<LabProgram> queue;
                Func<Map> request;
#if LIGHTSPACE_CHECKS
                int receipts = 0;
#endif
                Rights editor=Rights.Read|Rights.Interact|Rights.View;
                using(var watch=new UsageSample.ForegroundCheck(task))
                {
                    Func<Map> inspect=()=>client.Tool("inspect_controls",new {workspace_id=id,offset=0});
                    Action<Map,string> invoke=(page,label)=>client.Tool("invoke_control",new {
                        workspace_id=id,control_id=EditorButton(page,label)});
                    Func<string,Map> state=run=>client.Tool("get_run_result",new {workspace_id=id,run_id=run});
                    queue=()=>{
                        Check(Equals(inspect()["saved"],true),"Unsaved document");
                        var reply=client.Tool("submit_program",submit);
                        var item=task.Programs.Pending;
                        Check(item!=null && Equals(reply["run_id"],item.Id) && Equals(reply["state"],"awaiting_review") &&
                            Equals(state(item.Id)["state"],"awaiting_review") && task.Programs.Latest==null && !owner.RunningProgram(task),
                            "Approval did not gate saved files");
                        return item;
                    };
                    Action<string,string> write=(name,text)=>{
                        var page=inspect();
                        Check(Equals(page["active_file"],name) && Equals(page["saved"],true),"Wrong active file before edit");
                        string old=(string)page["text"], file=name=="main.py"?target:inputFile;
                        string change=EditorButton(page,"切换到 "+(name=="main.py"?"input.txt":"main.py"));
                        client.Tool("set_control_text",new {workspace_id=id,control_id=EditorButton(page,name+" 全文"),value=text});
                        page=inspect();
                        Check(Equals(page["active_file"],name) && Equals(page["text"],text) && Equals(page["saved"],false) &&
                            File.ReadAllText(file)==old && ((object[])page["controls"]).Length==2,"Unexpected dirty state");
                        Reject(client.Raw("invoke_control",new {workspace_id=id,control_id=change}),"stale");
                        if ((owner.State().Rights&Rights.Execute)!=0)
                        {
                            inspect();
                            Reject(client.Raw("submit_program",submit),"code_dirty");
                        }
                        invoke(inspect(),"保存 "+name);
                        page=inspect();
                        Check(File.ReadAllBytes(file).SequenceEqual(Wire.Utf8.GetBytes(text)) && Equals(page["saved"],true) &&
                            Equals(page["text"],text),"Wrong save bytes");
                        invoke(page,"重新打开 "+name);
                        page=inspect();
                        Check(Equals(page["active_file"],name) && Equals(page["saved"],true) &&
                            Equals(page["text"],text) && File.ReadAllText(file)==text,"Reopen failed");
                        Console.WriteLine("PASS VS Code "+name+": dirty, stale switch rejected, save, reopen, independent disk readback");
                    };
                    var first=inspect();
                    Check(Equals(first["active_file"],"main.py") && Equals(first["text"],"") &&
                        File.ReadAllText(target)=="" && File.ReadAllText(inputFile)=="","Not two empty files");
                    Reject(client.Raw("submit_program",submit),"not_granted");
                    Reject(client.Raw("set_control_text",new {workspace_id=id,control_id=EditorButton(first,"main.py 全文"),
                        value="blocked"}),"not_granted");
                    var edit=client.Tool("request_access",new {workspace_id=id,mode="application",execution_mode="independent",
                        require_agent=true,permissions=new[]{"read","interact","view"},one_frame=false,
                        duration_minutes=5,purpose="编辑并重开两份练习文件"});
                    owner.Authorize((string)edit["code"],editor,false);
                    foreach (string when in new[]{"read_pixels","commit_capture_workspace"})
                    {
                        int requests=0,copies=0;
                        var previous=task.LastFrame;
                        owner.TestBoundary=step=>{
                            if (step=="read_pixels") ++requests;
                            if (step=="commit_capture_workspace") ++copies;
                            if (step==when) owner.Pause(true);
                        };
                        try
                        {
                            var reply=client.Raw("capture_workspace",new {workspace_id=id});
                            Check(owner.State().Paused && requests==1 && copies==(when=="read_pixels"?0:1) &&
                                task.LastFrame==previous,"Expired image published "+when+" "+requests+"/"+copies);
                            Reject(reply,"expired");
                            Console.WriteLine("PASS paused at "+when+", worker requests="+requests+
                                ", frames staged="+copies+", UI changes=0, client images=0");
                        }
                        finally { owner.TestBoundary=null; owner.Pause(false); }
                        Thread.Sleep(1100);
                    }
                    var empty=CodeImage(client,id,"project-empty");
                    Check(task.LastFrame!=null && task.LastFrame.Png.SequenceEqual(empty),"Valid frame not committed");
                    var turn=EditorButton(inspect(),"切换到 input.txt");
                    owner.TestBoundary=step=>{ if (step=="commit_invoke_control") owner.Pause(true); };
                    try
                    {
                        var answer=client.Raw("invoke_control",new {workspace_id=id,control_id=turn});
                        Check(owner.State().Paused,"Missed application commit boundary");
                        Reject(answer,"partial");
                    }
                    finally { owner.TestBoundary=null; owner.Pause(false); }
                    var other=inspect();
                    Check(Equals(other["active_file"],"input.txt"),"Application did not commit expected change");
                    invoke(other,"切换到 main.py");
                    Console.WriteLine("PASS pause after actual editor tab switch reports partial, no automatic retry");
                    write("main.py",wrong);
                    invoke(inspect(),"切换到 input.txt");
                    write("input.txt",sample);
                    string originalTab=EditorButton(inspect(),"重新打开 input.txt");
                    int stages=0;
                    owner.TestBoundary=step=>{
                        if (step=="permit_invoke_control" && ++stages==2) owner.Pause(true);
                    };
                    try
                    {
                        var interrupted=client.Raw("invoke_control",new {workspace_id=id,control_id=originalTab});
                        Check(stages==2 && owner.State().Paused,"Missed pause after close");
                        Reject(interrupted,"partial");
                    }
                    finally { owner.TestBoundary=null; owner.Pause(false); }
                    Check(File.ReadAllText(target)==wrong && File.ReadAllText(inputFile)==sample,
                        "Interrupted reopen damaged saved files");
                    Reject(client.Raw("invoke_control",new {workspace_id=id,control_id=originalTab}),"inspect_required");
                    Console.WriteLine("PASS close accepted, pause withheld reopen, two saved files unchanged, old ticket denied");
                    var remaining=inspect();
                    Check(Equals(remaining["active_file"],"main.py") && Equals(remaining["text"],wrong) &&
                        Equals(remaining["other_text"],sample) && Equals(remaining["closed_file"],"input.txt") &&
                        ((object[])remaining["controls"]).Length==1,"Missing interrupted state");
                    string repair=EditorButton(remaining,"恢复 input.txt 标签页");
                    Thread.Sleep(1100);
                    var recoveryImage=CodeImage(client,id,"project-interrupted");
                    Check(!recoveryImage.SequenceEqual(empty),"Wrong surviving tab image");
                    inspect();
                    Reject(client.Raw("invoke_control",new {workspace_id=id,control_id=repair}),"stale");
                    invoke(inspect(),"恢复 input.txt 标签页");
                    var restored=inspect();
                    Check(!restored.ContainsKey("closed_file") && Equals(restored["active_file"],"input.txt") &&
                        Equals(restored["text"],sample) && Equals(restored["other_text"],wrong) &&
                        File.ReadAllText(target)==wrong && File.ReadAllText(inputFile)==sample,"Lost project after resume");
                    Console.WriteLine("PASS inspected partial state, imaged surviving tab, explicit fresh restore, exact two-file readback");
                    Thread.Sleep(1150);
                    var picture=CodeImage(client,id,"project-input");
                    Check(!picture.SequenceEqual(empty),"Stale input frame");
                    invoke(inspect(),"切换到 main.py");
                    Reject(client.Raw("submit_program",submit),"not_granted");
                    request=()=>client.Tool("request_access",new {workspace_id=id,mode="application",
                        execution_mode="independent",require_agent=true,permissions=new[]{"read","interact","view","execute"},
                        one_frame=false,duration_minutes=4,purpose="提交已保存的程序与输入，逐次审阅运行"});
                    var declined=request();
                    Check(owner.DeclineChange((string)declined["code"]) && owner.State().Rights==editor,"Declining changed scope");
                    Reject(client.Raw("submit_program",submit),"not_granted");
                    var more=request();
                    owner.Authorize((string)more["code"],editor|Rights.Execute,false);
                    Reject(client.Raw("submit_program",submit),"inspect_required");
                    Reject(client.Raw("submit_program",new {workspace_id=id,language="python",code="print(1)",stdin=""}),"saved_required");
                    Console.WriteLine("PASS explicit upgrade only, decline restored original editor, no injection of inline code");
                    client.Tool("revoke_permission",new {workspace_id=id,permission="interact"});
                    var both=inspect();
                    Check(owner.State().Rights==(Rights.Read|Rights.View|Rights.Execute) &&
                        Equals(both["active_file"],"main.py") && Equals(both["text"],wrong) && Equals(both["saved"],true) &&
                        Equals(both["other_file"],"input.txt") && Equals(both["other_text"],sample),"Incomplete read-only project");
                    Reject(client.Raw("invoke_control",new {workspace_id=id,
                        control_id=EditorButton(both,"切换到 input.txt")}),"not_granted");
                    inspect();
                    using (var held=new FileStream(inputFile,FileMode.Open,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete))
                        Reject(client.Raw("submit_program",submit),"code_verify");
                    Check(task.Programs.Pending==null && task.Valid,"Writer allowed or damaged session");
                    Reject(client.Raw("submit_program",submit),"inspect_required");
                    Console.WriteLine("PASS read-only project shows both files, hidden writer denies review, reinspection required");
                    var restore=request();
                    owner.Authorize((string)restore["code"],editor|Rights.Execute,false);
                    var proposal=queue();
                    Check(proposal.Code==wrong && proposal.Stdin==sample,"Wrong review material");
                    int notices=0;
                    var notice=new ManagerForm.ApprovalNotice();
                    Check(notice.TrySend(owner.State(),0,()=>{},(a,b)=>{
                        Check(b.Contains(proposal.Id.Substring(0,8)) && !b.Contains("samples"),"Review notification leaked content");
                        notices++;
                    }) && !notice.TrySend(owner.State(),8000,()=>{},(a,b)=>notices++) && notices==1,
                        "Review notification dispatch");
                    Reject(client.Raw("submit_program",submit),"review_pending");
                    Reject(client.Raw("set_control_text",new {workspace_id=id,control_id=EditorButton(inspect(),"main.py 全文"),
                        value="blocked"}),"review_pending");
                    ReviewMustFail(()=>owner.RunProgram(task,proposal,false));
                    ReviewMustFail(()=>owner.RunProgram(task,new LabProgram(proposal.Code,proposal.Stdin),true));
                    owner.RejectProgram(task,proposal);
                    Check(Equals(state(proposal.Id)["state"],"rejected"),"Wrong rejection state");
                    ReviewMustFail(()=>owner.RunProgram(task,proposal,true));
                    var withdrawn=queue();
                    client.Tool("revoke_permission",new {workspace_id=id,permission="execute"});
                    Check(task.Programs.Pending==null && owner.State().Rights==editor,"Execution grant retained");
                    ReviewMustFail(()=>owner.RunProgram(task,withdrawn,true));
                    Reject(client.Raw("get_run_result",new {workspace_id=id,run_id=withdrawn.Id}),"expired_run");
                    var again=request();
                    owner.Authorize((string)again["code"],editor|Rights.Execute,false);
                    ReviewMustFail(()=>owner.RunProgram(task,withdrawn,true));
                    Console.WriteLine("PASS exact review binding, notification, rejected submission, revoked approval and stale result");
                    var bug=queue();
                    owner.RunProgram(task,bug,true);
                    var failed=state(bug.Id);
                    Check(Equals(failed["state"],"error") && ((string)failed["stderr"]).Contains("ValueError")
                        && ((string)failed["stderr"]).Contains("timeout"),"Wrong diagnostic for bad conversion");
                    Console.WriteLine("PASS saved program failed on timeout token as expected, ValueError returned through MCP");
                    write("main.py",source);
                    Thread.Sleep(1150);
                    var corrected=CodeImage(client,id,"project-fixed");
                    Check(!corrected.SequenceEqual(picture) && !corrected.SequenceEqual(empty),"Repeated source image");
                    var fixedItem=queue();
                    Check(fixedItem.Code==source && fixedItem.Stdin==sample,"Corrected source mismatch");
                    owner.RunProgram(task,fixedItem,true);
                    var ok=state(fixedItem.Id);
                    Check(Equals(ok["state"],"ok") && ((string)ok["stdout"]).Trim()=="received=4 lost=1 mean_ms=21.50 max_ms=35",
                        "Incorrect output for original input");
                    ReviewMustFail(()=>owner.RunProgram(task,fixedItem,true));
                    invoke(inspect(),"切换到 input.txt");
                    write("input.txt",additional);
                    var fresh=queue();
                    Check(fresh.Code==source && fresh.Stdin==additional,"Wrong additional input snapshot");
                    owner.RunProgram(task,fresh,true);
                    var extra=state(fresh.Id);
                    Check(Equals(extra["state"],"ok") && ((string)extra["stdout"]).Trim()=="received=3 lost=2 mean_ms=11.67 max_ms=17",
                        "Incorrect output for extra input");
                    Console.WriteLine("PASS two independent checks: "+((string)ok["stdout"]).Trim()+" / "+((string)extra["stdout"]).Trim());
#if LIGHTSPACE_CHECKS
                    var withheld = queue();
                    owner.TestPythonBoundary = phase => {
                        if (phase == "returned") { owner.Pause(true); owner.Pause(false); }
                    };
                    string message = "";
                    try { owner.RunProgram(task, withheld, true); }
                    catch (InvalidOperationException error) { message = error.Message; }
                    finally { owner.TestPythonBoundary = null; }
                    Check(message.Contains("Python 已结束") && message.Contains("结果未交付") &&
                        task.Programs.Latest == null && !owner.State().Busy && !owner.State().CleanupFailed,
                        "Completion was confused with a pre-start refusal or a published result");
                    Reject(client.Raw("get_run_result", new {workspace_id=id, run_id=withheld.Id}), "expired_run");
                    Console.WriteLine("PASS Python completed before pause, result withheld");
#endif
                    invoke(inspect(),"切换到 main.py");
                    write("main.py","with open('python-running.txt','w') as f: f.write('ready')\n"+
                        "import time\ntime.sleep(10)\nprint('should not return')");
                    var local=task.LastProject;
                    Check(local!=null && local.Program==fresh && local.Text().Contains(fresh.Code) &&
                        local.Text().Contains(fresh.Stdin) && local.Text().Contains((string)extra["stdout"]) &&
                        !local.Text().Contains("python-running.txt"),"Local review history followed the wrong version");
#if LIGHTSPACE_CHECKS
                    foreach (string scenario in new[] { "pause", "revoke", "expiry" })
                    {
                        var item = queue();
                        var original = Field<Connection>(owner, "peer");
                        BeforePython(owner, task, folder, item, scenario, delegate
                        {
                            if (scenario == "pause") { owner.Pause(true); owner.Pause(false); }
                            else if (scenario == "revoke") Check(owner.RevokeConnection(original.LocalId), "Revoke failed");
                            else Interlocked.Exchange(ref advance, original.Until - elapsed.ElapsedMilliseconds);
                        });
                        if (scenario != "pause")
                        {
                            var closed = client.Tool("get_workspace_status", new {mode="application"});
                            Check(Equals(closed["state"], "disconnected") && original.Released &&
                                original.EndReason == (scenario == "revoke" ? "revoked" : "expired"),
                                "Wrong terminal grant state");
                            var read = client.Tool("request_access", new {mode="application", execution_mode="independent",
                                require_agent=true, permissions=new[]{"read"}, duration_minutes=scenario=="revoke" ? 1 : 4,
                                purpose="继续独立的时限测试"});
                            owner.Authorize((string)read["code"], Rights.Read, false);
                            var upgrade = request();
                            owner.Authorize((string)upgrade["code"], editor|Rights.Execute, false);
                        }
                        Reject(client.Raw("get_run_result", new {workspace_id=id, run_id=item.Id}), "expired_run");
                        ReviewMustFail(() => owner.RunProgram(task, item, true));
                    }
                    owner.TestPythonBoundary = phase => {
                        if (phase == "resumed") Interlocked.Increment(ref receipts);
                    };
#endif
                    var slow=queue();
                    var running=Task.Run(delegate {
                        try { owner.RunProgram(task,slow,true); return false; }
                        catch(InvalidOperationException error)
                        {
                            return error.Message.Contains("Python 已启动") && error.Message.Contains("结果未交付");
                        }
                    });
                    Check(SpinWait.SpinUntil(()=>owner.RunningProgram(task),2000),"Execution did not start");
                    string temporary=WaitForPython(owner,folder);
#if LIGHTSPACE_CHECKS
                    Check(SpinWait.SpinUntil(() => Volatile.Read(ref receipts) == 1, 1000), "Missing Python start receipt");
#endif
                    Check(Equals(state(slow.Id)["state"],"running"),"Execution no longer running");
                    client.Tool("revoke_permission",new {workspace_id=id,permission="read"});
                    Check(running.Wait(6000) && running.Result && !Directory.Exists(temporary) &&
                        !owner.State().CleanupFailed && !owner.State().Busy && task.Valid &&
                        owner.State().Rights==Rights.View && task.Programs.Latest==null && task.Programs.Pending==null,
                        "Failed to cancel and invalidate run, or editor stopped");
                    Reject(client.Raw("get_run_result",new {workspace_id=id,run_id=slow.Id}),"not_granted");
                    Reject(client.Raw("inspect_controls",new {workspace_id=id,offset=0}),"not_granted");
                    Check(task.LastProject==local,"Last completed local record lost");
                    Reject(client.Raw("get_run_result",new {workspace_id=id,run_id=fresh.Id}),"not_granted");
                    string report=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"saved-run-"+fresh.Id+".txt");
                    Saving.WriteNew(report,"txt",new System.Text.UTF8Encoding(false,true).GetBytes(local.Text()));
                    Check(File.ReadAllText(report)==local.Text(),"Export mismatch");
                    File.Delete(report);
                    Console.WriteLine("PASS linked revocation during run, no delivery, editor remains live");
                    Console.WriteLine("PASS original source, input, run and output kept locally only after revocation");
                }
                var finish=request();
                owner.Authorize((string)finish["code"],editor|Rights.Execute,false);
                var final=queue();
                var cleanup=Task.Run(delegate {
                    try { owner.RunProgram(task,final,true); return false; }
                    catch(InvalidOperationException error)
                    {
                        return error.Message.Contains("Python 已启动") && error.Message.Contains("结果未交付");
                    }
                });
                string last=WaitForPython(owner,folder);
#if LIGHTSPACE_CHECKS
                Check(SpinWait.SpinUntil(() => Volatile.Read(ref receipts) == 2, 1000), "Missing second start receipt");
                owner.TestPythonBoundary = null;
#endif
                owner.Stop("VS Code exercise QA");
                Check(!Directory.Exists(last) && cleanup.Wait(1000) && cleanup.Result &&
                    owner.State().Space==null && !owner.State().Stopping && !owner.State().Busy,"Stop reported prematurely");
                Check(!owner.State().CleanupFailed && !Directory.Exists(folder.Root) && task.LastProject==null,"Exercise cleanup failed");
                Console.WriteLine("PASS dedicated editor and runner cleanup, scripted reviews only");
            }
            return 0;
        }
    }
}
