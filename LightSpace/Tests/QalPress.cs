using System;
using System.Threading;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace LightSpace
{
    internal static partial class ApplicationTests
    {
        // Live Qt 6 regression only. These are small RGB regions of the
        // independently inspected Chinese QA profile, not a comparison of two
        // frames from the same run. A DPI, skin or font change requires review.
        private static void CheckCalculation(System.Drawing.Bitmap image)
        {
            Check(image.Width==825 && image.Height==900,"Unknown Qalculate layout, verify result manually");
            Action<int,int,int,int,string,string> region=(left,top,right,bottom,label,expected)=>{
                var rgb=new byte[(right-left)*(bottom-top)*3];
                int i=0;
                for (int y=top;y<bottom;y++)
                    for (int x=left;x<right;x++)
                    {
                        var pixel=image.GetPixel(x,y);
                        Check(pixel.A==255,"Transparent calculation region");
                        rgb[i++]=pixel.R;
                        rgb[i++]=pixel.G;
                        rgb[i++]=pixel.B;
                    }
                using(var sha=SHA256.Create())
                    Check(String.Equals(BitConverter.ToString(sha.ComputeHash(rgb)).Replace("-",""),expected,
                        StringComparison.OrdinalIgnoreCase),"Check calculation pixels for "+label);
            };
            region(6,420,87,448,"17 x 23","a509f650bd86a02a378b15339d4d9ee76a4585d9e7598d54608fa6c20ef3ee01");
            region(732,450,820,493,"= 391","7f0d09ee321d19adee3b02ad8cab867cb9cb673a809303534bd11a558311c7d5");
            region(766,195,818,259,"607 and 391","f8b888acac79b43863e36fd8222ca6eaec7b13cf44326d7d5442905579ab6461");
            region(595,263,818,294,"hex 0187","10c37d8ef188298ff3c5c7195ae971460d489e8b33b0bc4cd944c950dff01e8a");
            Console.WriteLine("PASS expression, result, octal, decimal and hex pixels");
        }

        public static int QalPress(bool direct, bool drawing=false)
        {
            var account=AgentIdentity.Load();
            string zip=Environment.GetEnvironmentVariable("LIGHTSPACE_TEST_QALCULATE_ZIP");
            Check(!String.IsNullOrEmpty(zip) && File.Exists(zip),"Set LIGHTSPACE_TEST_QALCULATE_ZIP to the dedicated archive");
            using (var tree=new AgentFolder(account.Sid,Guid.NewGuid(),Guid.NewGuid(),true))
            using (var owner=new Coordinator())
            using (var server=new AccessServer(owner))
            {
                string path=null;
                using (var f=File.OpenRead(zip))
                using (var hash=SHA256.Create())
                {
                    Check(BitConverter.ToString(hash.ComputeHash(f)).Replace("-","")==
                        "6E8A39DF926D6EAE4E9139472B550A8E72A359888FD2F5AB6F060ACC73FA677A","source");
                    f.Position=0;
                    using(var z=new ZipArchive(f,ZipArchiveMode.Read))
                    {
                        var program=z.Entries.Single(e=>e.Name=="qalculate-qt.exe");
                        string prefix=program.FullName.Substring(0,program.FullName.Length-program.Name.Length);
                        foreach (var e in z.Entries)
                        {
                            if(!e.FullName.StartsWith(prefix,StringComparison.Ordinal)|| e.Name=="") continue;
                            string rel=e.FullName.Substring(prefix.Length);
                            if (e!=program && !rel.EndsWith(".dll",StringComparison.OrdinalIgnoreCase) &&
                                !rel.EndsWith(".xml") && !rel.EndsWith(".conf") && !rel.EndsWith(".dat") &&
                                !rel.EndsWith(".json") && !rel.EndsWith(".txt")) continue;
                            Check(!rel.Contains("..")&&!rel.Contains(":")&&!rel.Contains("\\")&&!Path.IsPathRooted(rel),"bad path");
                            string target=Path.GetFullPath(Path.Combine(tree.Root,rel));
                            Check(target.StartsWith(tree.Root.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase),"escaped");
                            Directory.CreateDirectory(Path.GetDirectoryName(target));
                            using (var dest=File.Open(target,FileMode.CreateNew,FileAccess.Write))
                            using (var src=e.Open()) src.CopyTo(dest);
                            if(e==program) path=target;
                        }
                    }
                }
                var settings=Path.Combine(tree.Root,"user");
                Directory.CreateDirectory(settings);
                File.WriteAllText(Path.Combine(settings,"qalculate-qt.cfg"),"version=5.13.0\nallow_multiple_instances=1\ncheck_version=0\nauto_update_exchange_rates=0\n",new System.Text.UTF8Encoding(false));
                ApplicationImage im;
                ApplicationChannel.CheckProgram(path,out im,true);
                const string alias="计算器实验";
                if (drawing) Check(im.Widgets==6,"Qt 6 drawing extension unavailable");
                var item=new AppEntry(alias,path,im.Fingerprint,false,true,drawing ? im.Widgets : 0);
                using(var client=new Client())
                {
                    var request=client.Tool("request_access",new {mode="application",purpose="独立账户计算器核验",app_name=alias,prepare=true,
                        execution_mode="independent",require_agent=true,permissions=new[]{"read"},duration_minutes=3});
                    owner.Start(item.Launch(owner.State().Request),(string)request["code"]);
                    var state=client.Tool("get_workspace_status",new{mode="application"});
                    var task=owner.State().Space;
                    string id=(string)state["workspace_id"];
                    Check(task.IsAgent && task.Id==id && task.Valid && (!drawing || task.Engine=="qt_widgets"),"identity and engine");
                    Console.WriteLine("SIMULATED approval for "+state["executionIdentity"]+" real MCP stdio");
                    using(var watch=new UsageSample.ForegroundCheck(task))
                    {
                        Thread.Sleep(1000);
                        var where=new {workspace_id=id};
                        var scan=new {workspace_id=id,offset=0};
                        var windows=client.Tool("list_app_windows",where);
                        foreach(Map row in (object[])windows["windows"]) Console.WriteLine("Window "+row["title"]+" enabled="+row["enabled"]);
                        Func<Map> inspect=()=>client.Tool("inspect_controls",scan);
                        Func<Map,Map[]> rows=r=>((object[])r["controls"]).Cast<Map>().ToArray();
                        var first=inspect();
                        Func<Map,Map> find=page=>rows(page).Single(r=>Equals(r["name"],"数字进制")&&Equals(r["role"],"checkbox"));
                        var initial=find(first);
                        Check(Equals(initial["value"],"未选中") && !((string)first["text"]).Contains("十进制:"),"Not default layout");
                        Console.WriteLine("Default panel closed. Simulated read-only access, mode "+(direct?"press":"invoke"));
                        var old=new {workspace_id=id,control_id=initial["control_id"]};
                        Denied(client.Raw("press_app_control",old),"not_granted");
                        Denied(client.Raw("invoke_control",old),"not_granted");
                        var grant=client.Tool("request_access",new {mode="application",purpose="打开数字进制面板并核对算式",workspace_id=id,
                            execution_mode="independent",require_agent=true,permissions=direct?new[]{"read","interact","press"}:new[]{"read","interact"},duration_minutes=3});
                        owner.Authorize((string)grant["code"],Rights.Read|Rights.Interact|(direct?Rights.Press:Rights.None),false);
                        string cmd=direct?"press_app_control":"invoke_control";
                        Denied(client.Raw(cmd,old),"inspect_required");
                        Denied(client.Raw("capture_workspace",where),"not_granted");
                        if (direct)
                        {
                            var ordinary=rows(inspect()).Single(r=>Equals(r["name"],"7"));
                            Denied(client.Raw(cmd,new {workspace_id=id,control_id=ordinary["control_id"]}),"unsupported");
                            var candidate=find(inspect());
                            Check(Equals(Wire.Field(candidate,"press_candidate"),true),"Missing tool hint");
                            var target=(string)candidate["control_id"];
                            int checks=0;
                            bool halted=false;
                            try { task.Act(target,"press","",()=>++checks<4); }
                            catch(LiveFailure failure) { halted=failure.Code=="expired"; }
                            Check(halted && checks==4 && Equals(find(inspect())["value"],"未选中"),
                                "Final pre-dispatch veto did not preserve panel state");
                            Console.WriteLine("PASS blocked after overlap checks, no toggle");
                            var expired=new {workspace_id=id,control_id=find(inspect())["control_id"]};
                            Thread.Sleep(30500);
                            Denied(client.Raw(cmd,expired),"stale");
                            Check(Equals(find(inspect())["value"],"未选中"),"Expired press modified the panel");
                            Console.WriteLine("PASS wrong control kind and expired ID blocked before toggle");
                        }
                        var button=new {workspace_id=id,control_id=find(inspect())["control_id"]};
                        client.Tool(cmd,button);
                        Denied(client.Raw(cmd,button),"inspect_required");
                        Thread.Sleep(850);
                        var open=inspect();
                        bool shown=Equals(find(open)["value"],"已选中") && ((string)open["text"]).Contains("十进制:");
                        Console.WriteLine("Panel state "+find(open)["value"]+" contents visible "+shown);
                        Check(shown,"Panel state alone is insufficient");
                        if (direct) {
                            client.Tool("revoke_permission",new{workspace_id=id,permission="press"});
                            Denied(client.Raw("press_app_control",new{workspace_id=id,control_id=find(inspect())["control_id"]}),"not_granted");
                            Console.WriteLine("PASS press required and revoked, prior ID rejected, no view");
                        }

                        Action<string> press=key=>{
                            var candidate=rows(inspect()).Single(r=>Equals(r["action"],"invoke")&&Equals(r["name"],key));
                            client.Tool("invoke_control",new{workspace_id=id,control_id=candidate["control_id"]});
                            Thread.Sleep(400);
                            Console.WriteLine("Pressed "+key);
                        };
                        foreach (var key in new[]{"1","7","×","2","3","="}) press(key);
                        Thread.Sleep(650);
                        var after=inspect();

                        var w=client.Tool("list_app_windows",where);
                        foreach(Map row in (object[])w["windows"]) Console.WriteLine("After "+row["title"]);
                        string[] lines=((string)after["text"]).Split('\n').Select(l=>l.Trim()).ToArray();
                        int product=17*23;
                        int dec=Array.IndexOf(lines,product.ToString());
                        Check(shown && dec>0 && dec+1<lines.Length && !((string)first["text"]).Contains(product.ToString()) &&
                            lines[dec-1]==Convert.ToString(product,8) &&
                            lines[dec+1].Replace(" ","").TrimStart('0')==Convert.ToString(product,16),"Result unavailable");
                        Console.WriteLine("PASS independent 17*23 cross-check octal/decimal/hex");
                        if (drawing)
                        {
                            var frameAccess=client.Tool("request_access",new {mode="application",purpose="只核对一张计算结果图",
                                workspace_id=id,execution_mode="independent",require_agent=true,
                                permissions=new[]{"read","interact","view"},one_frame=true,duration_minutes=2});
                            owner.Authorize((string)frameAccess["code"],Rights.Read|Rights.Interact|Rights.View,true);
                            var shot=client.Raw("capture_workspace",where);
                            var parts=(object[])shot["content"];
                            if (Equals(Wire.Field(shot,"isError"),true))
                                throw new InvalidOperationException("Qt 6 capture failed "+((Map)parts[0])["text"]);
                            Check(parts.Length==2,"No calculator frame");
                            var info=Wire.Decode((string)((Map)parts[0])["text"]);
                            var png=(Map)parts[1];
                            Check(!info.ContainsKey("frame_id") && Equals(png["type"],"image") &&
                                Equals(png["mimeType"],"image/png"),"Unexpected ticket or file type");
                            var bytes=AgentProtocol.Bytes(png["data"],8*1024*1024);
                            using(var ms=new MemoryStream(bytes))
                            using(var decoded=new System.Drawing.Bitmap(ms))
                            {
                                Check(Equals(info["width"],decoded.Width) && Equals(info["height"],decoded.Height),
                                    "Unexpected calculator image size");
                                CheckCalculation(decoded);
                            }
                            Denied(client.Raw("capture_workspace",where),"not_granted");
                            File.WriteAllBytes(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"calc-result.png"),bytes);
                            Console.WriteLine("PASS Qt 6 real application PNG, single-use grant consumed");
                        }
                        client.Tool("revoke_permission",new{workspace_id=id,permission="all"});
                    }
                }
                owner.Stop("完成临时程序试验");
                Check(!owner.State().CleanupFailed,"cleanup");
            }
            Console.WriteLine("Probe exited. No user approval or acceptance implied.");
            return 0;
        }
    }
}