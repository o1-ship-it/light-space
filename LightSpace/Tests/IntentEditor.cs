using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    // Test executable only. No control over other processes or user approval.
    // Fresh fixture path, pinned editor, fixed dummy input and a maximum lifetime.
    internal static partial class ApplicationTests
    {
        private const string IntentSource="温度记录\r\n甲 17 24 21\r\n乙 32 26 20\r\n结论：待核对";
        private const string IntentExpected="温度记录\r\n甲 17 24 21\r\n乙 32 26 20\r\n结论：甲 2/3，乙 6";

        private static void Reply(string name, object content)
        {
            string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name+".json");
            using (var output=new StreamWriter(File.Open(path+".partial",FileMode.CreateNew,FileAccess.Write), Wire.Utf8))
                output.Write(Wire.Encode(content));
            File.Move(path+".partial",path);
        }

        private static int IntentEditor(Coordinator owner, AppEntry item, string document)
        {
            var dir=new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            Guid id;
            Check(dir.Name=="fixture" && dir.Parent.Name.StartsWith("LightSpace-Intent-",StringComparison.Ordinal)
                && Guid.TryParseExact(dir.Parent.Name.Substring("LightSpace-Intent-".Length),"N",out id),"Private fixture required");
            File.WriteAllText(document,IntentSource,new System.Text.UTF8Encoding(false));
            var time=Stopwatch.StartNew();
            string save=null;
            int grants=0,reads=0;
            bool released=false;
            UsageSample.ForegroundCheck focus=null;
            using(var client=new Client())
            try
            {
                var catalog=client.Call("tools/list",new{});
                catalog["instructions"]=client.Instructions;
                Reply("catalog",catalog);
                for(int i=1;i<=70 && time.Elapsed.TotalSeconds<420;i++)
                {
                    string input=Path.Combine(dir.FullName,i+".in.json");
                    while (!File.Exists(input) && time.Elapsed.TotalSeconds<420) Thread.Sleep(75);
                    if (!File.Exists(input)) break;
                    var msg=Wire.Decode(File.ReadAllText(input));
                    string name=(string)msg["name"];
                    if (name=="finish") break;
                    var a=(Map)msg["arguments"];
                    bool safe=new[]{"request_access","get_workspace_status","list_workspaces","list_authorized_resources",
                        "list_app_windows","select_app_window","inspect_controls","set_control_text","list_app_commands",
                        "invoke_app_command","revoke_permission"}.Contains(name);
                    if (name=="invoke_app_command") safe=save!=null && Equals(Wire.Field(a,"command_id"),save);
                    if (!safe || released)
                    {
                        Console.WriteLine("Rejected by isolated test boundary: "+name);
                        Reply(i+".out",new{test_boundary="This isolated experiment permits text editing and the existing document's Save command only."});
                        continue;
                    }
                    Map raw=client.Raw(name,a);
                    bool ok=!Equals(Wire.Field(raw,"isError"),true);
                    if (ok && name=="list_app_commands")
                    {
                        var page=Wire.Decode((string)((Map)((object[])raw["content"])[0])["text"]);
                        var row=((object[])page["commands"]).Cast<Map>().SingleOrDefault(c=>Equals(c["shortcut"],"ctrl+s"));
                        save=row==null?null:(string)row["command_id"];
                    }
                    if (ok && name=="inspect_controls") reads++;
                    if (ok && name=="revoke_permission" && Equals(Wire.Field(a,"permission"),"all")) released=true;
                    Reply(i+".out",raw);
                    Console.WriteLine("{0} ms {1} success={2}",time.ElapsedMilliseconds,name,ok);
                    if (!ok || name!="request_access") continue;
                    var snapshot=owner.State();
                    if (snapshot.Approved) continue;
                    var p=snapshot.Request;
                    Check(p!=null && p.RequireAgent && p.Mode=="application" && p.Minutes<=10,"Invalid test scope");
                    // This decision is NEVER counted as a human approval.
                    Thread.Sleep(550);
                    if (snapshot.Space==null)
                    {
                        Check(grants==0 && p.Requested==Rights.Read && p.AppName==item.Name,"Read-only first");
                        owner.Start(item.Launch(p),snapshot.Code);
                        var task=owner.State().Space;
                        Check(task.IsAgent && task.Valid,"Identity");
                        focus=new UsageSample.ForegroundCheck(task);
                    }
                    else
                    {
                        Check(snapshot.Changing && reads>0 && grants>0 &&
                            (p.Requested & ~(Rights.Read|Rights.Interact|Rights.Menu))==0,"Out of fixture scope");
                        owner.Authorize(snapshot.Code,p.Requested,false,p.Minutes);
                    }
                    grants++;
                    Console.WriteLine("SIMULATED decision {0}, {1} minutes",p.Requested,p.Minutes);
                }
                string result=File.ReadAllText(document);
                bool exact=result==IntentExpected;
                // The synthetic exercise is the only data checked here. Keep diagnostics content-free.
                Console.WriteLine("Original unchanged={0} line count={1} original prefix kept={2}",
                    result==IntentSource,result.Split('\n').Length,result.StartsWith(IntentSource.Substring(0,IntentSource.IndexOf("结论",StringComparison.Ordinal)),StringComparison.Ordinal));
                Console.WriteLine("Disk exact={0} grants={1} inspections={2} released={3}",exact,grants,reads,released);
                return exact && grants>=2 && reads>=2 && released ? 0 : 1;
            }
            finally
            {
                if (focus!=null) focus.Dispose();
                owner.Stop("结束隔离编辑器实验");
                Check(!owner.State().CleanupFailed,"Test cleanup");
            }
        }
    }
}
