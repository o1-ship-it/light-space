using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal static partial class ApplicationTests
    {
        private static void WaitForEditor(Func<bool> ready,string reason)
        {
            var timer=System.Diagnostics.Stopwatch.StartNew();
            while (!ready())
            {
                Check(timer.ElapsedMilliseconds<4500,reason);
                Thread.Sleep(100);
            }
        }

        // Optional genuine AkelPad v4.10.0.9 x64 run. Human approval is
        // simulated in this isolated manager. No plugins or shell extensions.
        internal static int PortableEditor(bool natural=false,string temporarySession=null,bool compatibility=false)
        {
            var account=AgentIdentity.Load();
            using(var tree=new AgentFolder(account.Sid,Guid.NewGuid(),Guid.NewGuid(),true))
            using(var owner=new Coordinator())
            using(var server=new AccessServer(owner))
            {
                Check(SpinWait.SpinUntil(()=>server.Available,3000),"No isolated server");
                const string alias="实验记录编辑器";
                string path=Path.Combine(tree.Root,"AkelPad.exe");
                using(var file=File.OpenRead(Environment.GetEnvironmentVariable("LIGHTSPACE_TEST_AKELPAD_ZIP")))
                using(var hash=SHA256.Create())
                {
                    Check(BitConverter.ToString(hash.ComputeHash(file)).Replace("-","")==
                        "167BE6DF1473EBDE965074DE804D1A26DA87990C651B9EDE47A6C37790F567A0","Unexpected portable build");
                    file.Position=0;
                    using(var archive=new ZipArchive(file,ZipArchiveMode.Read))
                    foreach(string name in new[]{"AkelPad.exe","akeledit.dll"})
                    using(var input=archive.GetEntry(name).Open())
                    using(var output=File.Open(Path.Combine(tree.Root,name),FileMode.CreateNew,FileAccess.Write))
                        input.CopyTo(output);
                }
                string document=Path.Combine(tree.Home,"exercise.txt");
                File.WriteAllBytes(document,new byte[0]);
                File.WriteAllText(Path.Combine(tree.Root,"AkelPad.ini"),
                    "[Options]\r\nSaveSettings=2\r\nCmdLineBegin=/OpenFile(\""+document+"\", 65001, 0)\r\n",System.Text.Encoding.Unicode);
                ApplicationImage image;
                ApplicationChannel.CheckProgram(path,out image,true);
                if (temporarySession!=null)
                {
                    // Stage dummy material only. No connection, decisions or application
                    // operations here. The real manager must receive the human's choice.
                    Guid key;
                    Check(Guid.TryParseExact(temporarySession,"N",out key) && key!=Guid.Empty &&
                        Console.IsInputRedirected && Console.IsOutputRedirected,"Isolated editor test ID required");
                    string session=Path.Combine(new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory).Parent.FullName,
                        "LightSpace-Session-"+key.ToString("N"));
                    string library=Path.Combine(session,"applications.v1");
                    Check(AppLibrary.IsSessionDirectory(session) && File.Exists(Path.Combine(session,"LightSpace.Mcp.exe")) &&
                        !File.Exists(library) && (File.GetAttributes(session)&FileAttributes.ReparsePoint)==0,"Invalid isolated session");
                    const string rows="温度记录\r\n甲 18 27 24\r\n乙 10 11 12\r\n";
                    const string source=rows+"结论：待核对";
                    const string answer=rows+"结论：甲 3，乙 -9";
                    File.WriteAllText(document,source,new System.Text.UTF8Encoding(false));
                    new AppLibrary(library).Add(new AppEntry(alias,path,image.Fingerprint));
                    try
                    {
                        Console.WriteLine("ready");
                        Console.Out.Flush();
                        while (true)
                        {
                            string instruction=Console.ReadLine();
                            if (instruction==null || instruction=="close") return 0;
                            Check(instruction=="verify","Only disk verification supported");
                            byte[] data=AuthorizedFolder.SnapshotFile(document,new[]{"txt"},512);
                            string result=new System.Text.UTF8Encoding(false,true).GetString(data).TrimStart('\ufeff');
                            Console.WriteLine(result==answer?"exact":result==source?"unchanged":"mismatch");
                            Console.Out.Flush();
                        }
                    }
                    finally { File.Delete(library); }
                }
                var store=new AppLibrary(Path.Combine(tree.Root,"test.library"));
                store.Add(new AppEntry(alias,path,image.Fingerprint));
                var item=store.Lookup(alias);
                string route=compatibility?"current_user":"independent";
                if (natural) return IntentEditor(owner,item,document);
                string savedText,previous;
                using(var c=new Client())
                {
                    var request=c.Tool("request_access",new {mode="application",purpose="打开实验编辑器",
                        app_name=alias,prepare=true,execution_mode=route,require_agent=!compatibility,permissions=new[]{"read"},duration_minutes=3});
                    Check(Equals(request["executionMode"],route) && owner.State().Space==null,"premature launch");
                    var launch=item.Launch(owner.State().Request);
                    Check(launch.UseAgent!=compatibility,"catalog identity");
                    var wrong=item.Launch(owner.State().Request);
                    wrong.UseAgent=!wrong.UseAgent;
                    bool blocked=false;
                    // Never launch during the negative case, even on a regression.
                    wrong.Program="invalid";
                    try {owner.Start(wrong,(string)request["code"]);}
                    catch(InvalidOperationException) {blocked=true;}
                    Check(blocked && owner.State().Space==null && !owner.State().Approved,"mismatched launch");
                    owner.Start(launch,(string)request["code"]);
                    var state=c.Tool("get_workspace_status",new{mode="application"});
                    string id=(string)state["workspace_id"];
                    previous=id;
                    var t=owner.State().Space;
                    Check(Equals(state["executionMode"],route) && t.IsAgent!=compatibility && t.Id==id && t.Valid && owner.State().Rights==Rights.Read,"Wrong grant");
                    using(var watch=new UsageSample.ForegroundCheck(t))
                    {
                        var where=new{workspace_id=id};
                        var scan=new{workspace_id=id,offset=0};
                        Func<Map> inspect=()=>c.Tool("inspect_controls",scan);
                        Func<Map,Map[]> rows=p=>((object[])p["controls"]).Cast<Map>().ToArray();
                        Func<Map[]> windows=()=>((object[])c.Tool("list_app_windows",where)["windows"]).Cast<Map>().ToArray();
                        Func<string,Map> select=title=>{
                            Map current=null;
                            WaitForEditor(()=> (current=windows().SingleOrDefault(w=>Equals(w["title"],title) &&
                                Equals(w["enabled"],true)))!=null,"Window unavailable: "+title);
                            c.Tool("select_app_window",new{workspace_id=id,window_id=current["window_id"]});
                            return inspect();
                        };
                        const string main="exercise.txt - AkelPad";
                        var first=select(main);
                        Check((string)first["text"]=="","Wrong initial document");
                        var initial=rows(first).Single(m=>Equals(m["action"],"set_text"));
                        var forbidden=new {workspace_id=id,control_id=initial["control_id"],value="禁止写入"};
                        Denied(c.Raw("set_control_text",forbidden),"not_granted");
                        Denied(c.Raw("capture_workspace",where),"not_granted");
                        Denied(c.Raw("list_app_commands",where),"not_granted");
                        var scope=c.Tool("list_authorized_resources",where);
                        Check(Equals(scope["executionMode"],route) && Equals(scope["executionIdentity"],compatibility?"current_user":"light_space_agent"),"scope identity");
                        Denied(c.Raw("request_access",new{mode="application",purpose="测试拒绝切换身份",workspace_id=id,
                            execution_mode=compatibility?"independent":"current_user",require_agent=compatibility,
                            permissions=new[]{"read","interact"},duration_minutes=3}),"scope_mismatch");
                        Check(!owner.State().Changing && owner.State().Space==t && owner.State().Rights==Rights.Read,"cross mode amendment");
                        var more=c.Tool("request_access",new{mode="application",purpose="编辑替换并保存实验记录",
                            workspace_id=id,execution_mode=route,require_agent=!compatibility,permissions=new[]{"read","interact","menu"},duration_minutes=3});
                        Denied(c.Raw("inspect_controls",scan),"awaiting_approval");
                        owner.Authorize((string)more["code"],Rights.Read|Rights.Interact|Rights.Menu,false);
                        Check(owner.State().Space==t && owner.State().PairSeconds<=180,"Restarted or renewed");
                        Denied(c.Raw("capture_workspace",where),"not_granted");
                        Denied(c.Raw("list_key_targets",where),"not_granted");
                        Action<string> command=key=>{
                            var commands=((object[])c.Tool("list_app_commands",where)["commands"]).Cast<Map>();
                            var cmd=commands.Single(m=>key=="Read only" ? ((string)m["label"]).EndsWith("&Read only",StringComparison.Ordinal)
                                : Equals(m["shortcut"],key));
                            c.Tool("invoke_app_command",new {workspace_id=id,command_id=cmd["command_id"]});
                        };
                        command("Read only");
                        WaitForEditor(()=>!rows(inspect()).Any(m=>Equals(m["action"],"set_text")),"Read-only edit exposed");
                        command("Read only");
                        WaitForEditor(()=>rows(inspect()).Any(m=>Equals(m["action"],"set_text")),"Edit unavailable");
                        const string source="实验记录\r\nA=TODO\r\nB=TODO\r\nC=todo\r\nD=TODOlater\r\n备注=保留",
                            expected="实验记录\r\nA=完成\r\nB=完成\r\nC=todo\r\nD=TODOlater\r\n备注=保留";
                        var field=rows(inspect()).Single(m=>Equals(m["action"],"set_text"));
                        var write=new{workspace_id=id,control_id=field["control_id"],value=source};
                        c.Tool("set_control_text",write);
                        Denied(c.Raw("set_control_text",write),"inspect_required");
                        Check((string)inspect()["text"]==source+"\r\n","Document readback");
                        Console.WriteLine("PASS AkelPad x64, simulated grant extension, "+route+", dynamic read-only and stale edit");
                        command("ctrl+r");
                        select("Replace");
                        Action<string,string> set=(name,value)=>{
                            var edit=rows(inspect()).Single(m=>Equals(m["action"],"set_text") && Equals(m["name"],name));
                            c.Tool("set_control_text",new {workspace_id=id,control_id=edit["control_id"],value});
                        };
                        set("What:","TODO");
                        set("With:","完成");
                        foreach (string name in new[]{"Match case","Whole word"})
                        {
                            var option=rows(inspect()).Single(m=>Equals(m["name"],name) && Equals(m["role"],"checkbox"));
                            Check(Equals(option["value"],"未选中"),"Unexpected default option");
                            c.Tool("invoke_control",new{workspace_id=id,control_id=option["control_id"]});
                            Check(rows(inspect()).Any(m=>Equals(m["name"],name) && Equals(m["value"],"已选中")),"Option stayed off");
                        }
                        var all=rows(inspect()).Single(m=>Equals(m["name"],"Replace all"));
                        // A modal confirmation can outlive BM_CLICK. Do not retry
                        // the action. Verify its precise outcome independently.
                        var result=c.Raw("invoke_control",new {workspace_id=id,control_id=all["control_id"]});
                        if (Equals(Wire.Field(result,"isError"),true))
                        {
                            Denied(result,"result");
                            Console.WriteLine("Observed ambiguous button delivery, checking modal without resubmission");
                        }
                        var info=select("AkelPad");
                        Check(((string)info["text"]).Contains("Count of changes: 2"),"Wrong replace count");
                        c.Tool("invoke_control",new{workspace_id=id,control_id=rows(info).Single()["control_id"]});
                        var close=rows(select("Replace")).Single(m=>Equals(m["name"],"Cancel"));
                        c.Tool("invoke_control",new{workspace_id=id,control_id=close["control_id"]});
                        WaitForEditor(()=>windows().Length==1,"Dialog remained open");
                        Check((string)select(main)["text"]==expected+"\r\n","Wrong replacement");
                        command("ctrl+z");
                        WaitForEditor(()=>(string)inspect()["text"]==source+"\r\n","Undo did not restore source");
                        command("ctrl+shift+z");
                        WaitForEditor(()=>(string)inspect()["text"]==expected+"\r\n","Redo changed selection");
                        Check(new FileInfo(document).Length==0,"Unexpected autosave");
                        command("ctrl+s");
                        WaitForEditor(()=>{
                            try {return File.ReadAllText(document)==expected;}
                            catch(IOException) {return false;}
                        },"Saved document mismatch");
                        // A successful WM_SETTEXT and a queued Save previously left the
                        // old bytes untouched unless another edit marked the document dirty.
                        const string finalText=expected+"\r\n校验=2/3 \ud83c\udf10";
                        var again=rows(inspect()).Single(m=>Equals(m["action"],"set_text"));
                        c.Tool("set_control_text",new{workspace_id=id,control_id=again["control_id"],value=finalText});
                        Check((string)inspect()["text"]==finalText+"\r\n" && File.ReadAllText(document)==expected,"Buffer vs disk");
                        command("ctrl+s");
                        WaitForEditor(()=>{
                            try {return File.ReadAllText(document)==finalText;}
                            catch(IOException) {return false;}
                        },"Direct edit looked correct but Save left original bytes on disk");
                        Console.WriteLine("PASS background direct replacement persisted by a single Save, no extra user edits");
                        // WM_SETTEXT previously discarded undo history. Verify
                        // the edit itself, independently of dialog-driven edits.
                        command("ctrl+z");
                        WaitForEditor(()=>(string)inspect()["text"]==expected+"\r\n","Direct replacement lost Undo");
                        Check(File.ReadAllText(document)==finalText,"Undo unexpectedly rewrote disk");
                        command("ctrl+shift+z");
                        WaitForEditor(()=>(string)inspect()["text"]==finalText+"\r\n","Direct replacement lost Redo");
                        Console.WriteLine("PASS undo/redo direct edit after Save, persisted file unchanged");
                        savedText=finalText;
                        // Veto at the IPC check immediately before replace, then
                        // immediately before caret reset. Never replay a write.
                        foreach(int stop in new[]{5,7})
                        {
                            var row=rows(inspect()).Single(m=>Equals(m["action"],"set_text"));
                            int n=0;
                            bool partial=false;
                            string changed=finalText+"!";
                            try { t.Act((string)row["control_id"],"set_text",changed,()=>++n<stop); }
                            catch(LiveFailure failure) {partial=failure.Code=="partial";}
                            Check(partial && n==stop && File.ReadAllText(document)==finalText,"Expected interrupted unsaved operation");
                            string buffer=(string)inspect()["text"];
                            Check(buffer==(stop==5?finalText:changed)+"\r\n","Unexpected buffer after veto at "+stop);
                            if (stop==7)
                            {
                                command("ctrl+z");
                                WaitForEditor(()=>(string)inspect()["text"]==finalText+"\r\n","Undo after interrupted caret reset");
                            }
                        }
                        Console.WriteLine("PASS blocked before document change and before caret reset, disk untouched");
                        var edited=rows(inspect()).Single(m=>Equals(m["action"],"set_text"));
                        c.Tool("revoke_permission",new{workspace_id=id,permission="interact"});
                        Denied(c.Raw("set_control_text",new{workspace_id=id,control_id=edited["control_id"],value="禁止写入"}),"not_granted");
                        Denied(c.Raw("list_app_commands",where),"not_granted");
                        Check((string)inspect()["text"]==finalText+"\r\n" && File.ReadAllText(document)==finalText,"Mutation after revoke");
                        c.Tool("revoke_permission",new{workspace_id=id,permission="all"});
                        Console.WriteLine("PASS case-sensitive whole words, count=2, undo/redo, exact Chinese document on disk and revoke");
                    }
                    owner.Stop("结束真实编辑器测试");
                    Check(!owner.State().CleanupFailed && !t.Valid,"Application cleanup failed");
                }
                // Fresh stdio connection and read-only grant. Verify the
                // application can reopen the bytes, not just the old buffer.
                using(var c=new Client())
                {
                    var request=c.Tool("request_access",new {mode="application",purpose="只读重开实验记录",
                        app_name=alias,prepare=true,execution_mode=route,require_agent=!compatibility,permissions=new[]{"read"},duration_minutes=3});
                    owner.Start(item.Launch(owner.State().Request),(string)request["code"]);
                    var t=owner.State().Space;
                    var state=c.Tool("get_workspace_status",new {mode="application"});
                    string id=(string)state["workspace_id"];
                    Check(t.IsAgent!=compatibility && t.Valid && t.Id==id && id!=previous &&
                        owner.State().Rights==Rights.Read,"Reopen did not isolate the new grant");
                    using(var watch=new UsageSample.ForegroundCheck(t))
                    {
                        var where=new {workspace_id=id};
                        Denied(c.Raw("list_app_commands",where),"not_granted");
                        Denied(c.Raw("capture_workspace",where),"not_granted");
                        Map page=null;
                        WaitForEditor(()=> {
                            page=c.Tool("inspect_controls",new {workspace_id=id,offset=0});
                            return Equals(page["title"],"exercise.txt - AkelPad") && Equals(page["text"],savedText+"\r\n");
                        },"Wrong document after reopen");
                        var field=((object[])page["controls"]).Cast<Map>().Single(m=>Equals(m["action"],"set_text"));
                        Denied(c.Raw("set_control_text",new {workspace_id=id,control_id=field["control_id"],value="禁止写入"}),"not_granted");
                        Check(File.ReadAllText(document)==savedText,"Reopen changed document");
                        c.Tool("revoke_permission",new {workspace_id=id,permission="all"});
                    }
                    owner.Stop("结束重开测试");
                    Check(!owner.State().CleanupFailed && !t.Valid,"Reopen cleanup failed");
                    Console.WriteLine("PASS fresh process and read-only grant, exact saved document reopened, no inherited edit");
                }
                store.Remove(alias);
            }
            return 0;
        }
    }
}

