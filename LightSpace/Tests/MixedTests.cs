using System;
using System.IO;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal static partial class ApplicationTests
    {
        private static Map MixedItem(Map page,string label)
        {
            var items=((object[])page["controls"]).Cast<Map>();
            var entry=items.SingleOrDefault(c=>Equals(c["name"],label));
            Check(entry!=null,"Missing mixed control: "+label);
            return entry;
        }

        private static Map ReadMixed(Workspace task)
        {
            var page=task.Inspect(0);
            var items=((object[])page["controls"]).Cast<Map>().ToArray();
            Check(!Wire.Encode(page).Contains("MASKED-") && !Wire.Encode(page).Contains("隐藏密码"),"Masked field exposed");
            Check(!items.Any(c=>Equals(c["name"],"禁用控件") || Equals(c["name"],"禁用容器按钮")),"Disabled target listed");
            Check(items.Count(c=>Equals(c["action"],"set_text"))==2,"Duplicate text target or missing field");
            Check(items.Select(c=>c["name"]).Distinct().Count()==items.Length,"Duplicated native or UIA row");
            Check(((string)page["text"]).Split('\n').Count(l=>l.Trim()=="计算机网络")==1,"Duplicate virtual label");
            return page;
        }

        private static bool Shows(Map page,string label)
        {
            return ((object[])page["controls"]).Cast<Map>().Any(c=>Equals(c["name"],label));
        }

        private static Map FoldOnce(Workspace w,Map page,string label,bool expand)
        {
            string before=(expand ? "展开 · " : "折叠 · ")+label;
            string after=(expand ? "折叠 · " : "展开 · ")+label;
            var item=MixedItem(page,before);
            Check(!Shows(page,after) && Equals(item["action"],"invoke") &&
                Equals(item["role"],expand ? "expand" : "collapse") &&
                Equals(item["value"],expand ? "已折叠" : "已展开"),"Missing directed state: "+label);
            string id=(string)item["control_id"];
            w.Act(id,"invoke","");
            Fails(()=>w.Act(id,"invoke",""),"stale");
            page=ReadMixed(w);
            Check(Shows(page,after) && !Shows(page,before),"Unchanged direction or both actions listed: "+label);
            return page;
        }

        private static void MixedBranches(Workspace w)
        {
            var page=ReadMixed(w);
            Check(!Wire.Encode(page).Contains("任务组") && !Wire.Encode(page).Contains("拒绝后不应显示"),
                "Collapsed native children exposed");
            int approvals=0;
            Fails(()=>w.Act(Control(page,"展开 · 轮次"),"invoke","",()=>{approvals++;return false;}),"expired");
            page=ReadMixed(w);
            Check(approvals==1 && !Wire.Encode(page).Contains("任务组"),"Revoked expansion");
            page=FoldOnce(w,page,"轮次",true);
            Check(!Wire.Encode(page).Contains("验收表") && Shows(page,"轮次 › 任务组"),"Unexpected native hierarchy");
            page=FoldOnce(w,page,"轮次 › 任务组",true);
            string name="轮次 › 任务组 › 验收表";
            Check(!Shows(page,"展开 · "+name),"Native leaf exposed as branch");
            w.Act(Control(page,name),"invoke","");
            page=ReadMixed(w);
            Check(Equals(MixedItem(page,name)["value"],"已选中") &&
                ((string)page["text"]).Contains("目录选择 验收表"),"Native leaf selection did not take effect");
            page=FoldOnce(w,page,"轮次 › 任务组",false);
            Check(!Shows(page,name),"Collapsed child is actionable");
            page=FoldOnce(w,page,"轮次",false);
            Fails(()=>w.Act(Control(page,"展开 · 未开放分组"),"invoke",""),"result");
            page=ReadMixed(w);
            Check(Shows(page,"展开 · 未开放分组") && !Wire.Encode(page).Contains("拒绝后不应显示") &&
                ((string)page["text"]).Contains("分组展开已拒绝"),"Vetoed branch reported as expanded");
            bool wpf=Shows(page,"折叠 · 地点"), wpfGroup=Shows(page,"展开 · 课程详情");
            if(wpf)
            {
                Check(Shows(page,"地点") && Shows(page,"南楼"),"Expansion removed selection operations");
                Fails(()=>w.Act(Control(page,"折叠 · 地点"),"invoke","",()=>false),"expired");
                page=FoldOnce(w,ReadMixed(w),"地点",false);
                Check(!Shows(page,"南楼") && !Shows(page,"北楼") && Shows(page,"地点"),"Stale WPF child access");
                page=FoldOnce(w,page,"地点",true);
                Check(Shows(page,"南楼") && !Shows(page,"展开 · 南楼"),"WPF leaf incorrect");
                if(wpfGroup)
                {
                    Check(!Shows(page,"核实名单"),"Collapsed group issued inner ID");
                    page=FoldOnce(w,page,"课程详情",true);
                    w.Act(Control(page,"核实名单"),"invoke","");
                    Check(SpinWait.SpinUntil(()=>((string)ReadMixed(w)["text"]).Contains("已核实名单"),4000),
                        "WPF inner action failed");
                    page=FoldOnce(w,ReadMixed(w),"课程详情",false);
                    Check(!Shows(page,"核实名单"),"Collapsed group retained child ID");
                }
                else Check(w.IsAgent,"WPF group missing on local fixture");
            }
            else Check(w.IsAgent && !Shows(page,"展开 · 地点"),"Unexpected WPF branch support");
            w.Act(Control(page,"异步更新目录"),"invoke","");
            page=ReadMixed(w);
            var replaced=Control(page,"展开 · 轮次");
            Fails(()=>w.Act(replaced,"invoke","",()=>{Thread.Sleep(1850);return true;}),"stale");
            var refreshed=ReadMixed(w);
            Check(Shows(refreshed,"展开 · 轮次") && !Wire.Encode(refreshed).Contains("任务组") &&
                ((string)refreshed["text"]).Contains("同名节点已替换") &&
                Equals(MixedItem(page,"轮次")["value"],MixedItem(refreshed,"轮次")["value"]),
                "Replacement node operated or selection changed");
            w.Act(Control(refreshed,"异步更新目录"),"invoke","");
            page=ReadMixed(w);
            string stale=Control(page,wpfGroup ? "展开 · 课程详情" : "展开 · 轮次");
            Fails(()=>w.Act(stale,"invoke","",()=>{Thread.Sleep(1850);return true;}),"stale");
            page=ReadMixed(w);
            Check(Shows(page,"折叠 · 轮次") && ((string)page["text"]).Contains("程序已更新分组") &&
                !Shows(page,"展开 · 同名分组") && !Shows(page,"同名分组") &&
                !Wire.Encode(page).Contains("不可见末行") && !Wire.Encode(page).Contains("样本甲"),"Stale direction, ambiguous branch or offscreen row");
            Console.WriteLine("PASS "+w.ExecutionIdentity+" directed two-level native tree, leaf selection, collapse, veto, replacement, stale direction, duplicate and offscreen refusal. WPF "+
                (wpf ? (wpfGroup ? "tree and group verified" : "tree only") : "provider lacks tree expansion state"));
        }

        private static void MixedTarget(string target,bool agent)
        {
            var options=OptionsFor(target);
            options.ManagedDrawing=options.UseAgent=agent;
            using(var w=new Workspace(options))
            using(var watch=new UsageSample.ForegroundCheck(w))
            {
                Check(w.IsAgent==agent && w.Valid,"Wrong execution identity");
                Check(SpinWait.SpinUntil(()=>((object[])w.Inspect(0)["controls"]).Cast<Map>()
                    .Any(c=>Equals(c["name"],"课程名称")),6000),"Missing WPF subtree");
                var page=ReadMixed(w);
                Console.WriteLine("Mixed "+w.ExecutionIdentity+" controls="+((object[])page["controls"]).Length);
                Check(Equals(MixedItem(page,"纳入模拟项")["role"],"checkbox"),"Wrong native checkbox");
                Check(Equals(MixedItem(page,"东校区")["value"],"已选中") &&
                    Equals(MixedItem(page,"下午班")["value"],"未选中"),"Missing native choice state");
                var old=Control(page,"下午班");
                ReadMixed(w);
                Fails(()=>w.Act(old,"invoke",""),"stale");
                foreach(var label in new[]{"课程名称","审核打印","西校区","下午班"})
                {
                    var item=MixedItem(ReadMixed(w),label);
                    var action=(string)item["action"];
                    var id=(string)item["control_id"];
                    int requests=0;
                    Fails(()=>w.Act(id,action,action=="set_text" ? "拒绝的输入" : "",
                        ()=>{ requests++; return false; }),"expired");
                    Check(requests==1,"Missing dispatch approval");
                    Fails(()=>w.Act(id,action,""),"stale");
                    var untouched=ReadMixed(w);
                    Check(Equals(MixedItem(untouched,label)["value"],item["value"]) &&
                        !Wire.Encode(untouched).Contains("拒绝的输入"),"Rejected event reached the app");
                }
                w.Act(Control(ReadMixed(w),"课程名称"),"set_text","测试课");
                page=ReadMixed(w);
                Check(Equals(MixedItem(page,"课程名称")["value"],"测试课"),"Virtual field lost");
                foreach(var label in new[]{"审核打印","选择文档","计算机网络","实验二"})
                {
                    var item=MixedItem(page,label);
                    string id=(string)item["control_id"];
                    w.Act(id,"invoke","");
                    Fails(()=>w.Act(id,"invoke",""),"stale");
                    page=ReadMixed(w);
                    if (label=="实验二" && Equals(item["role"],"button"))
                        Check(((string)page["text"]).Contains("实验序号 1"),"Tab invocation did not change tab");
                    else Check(Equals(MixedItem(page,label)["value"],"已选中"),"Selection not applied: "+label);
                }
                bool tree=((object[])page["controls"]).Cast<Map>().Any(c=>Equals(c["name"],"南楼"));
                if (tree)
                {
                    w.Act(Control(page,"南楼"),"invoke","");
                    page=ReadMixed(w);
                    Check(Equals(MixedItem(page,"南楼")["value"],"已选中"),"Tree selection failed");
                }
                else Check(agent && ((string)page["text"]).Contains("南楼"),"Unexpected missing tree node");
                w.Act(Control(page,"提交选择"),"invoke","");
                Check(SpinWait.SpinUntil(()=>((string)ReadMixed(w)["text"]).Contains(
                    "已选择 测试课 计算机网络 1 "+(tree ? "南楼" : "未选楼")+" True True"),4000),"Missing selection result");
                Console.WriteLine("PASS "+w.ExecutionIdentity+" mixed WinForms/WPF, no duplicate rows or passwords, revoked operations, WPF edit, radio, toggle, list, tab, tree "+
                    (tree ? "selected" : "read-only (no selection pattern)")+", final result verified");
                foreach(var label in new[]{"纳入模拟项","西校区","下午班"})
                {
                    var item=MixedItem(ReadMixed(w),label);
                    Check(Equals(item["value"],"未选中"),"Wrong choice baseline");
                    w.Act((string)item["control_id"],"invoke","");
                    page=ReadMixed(w);
                    Check(Equals(MixedItem(page,label)["value"],"已选中") &&
                        ((string)page["text"]).Contains(label=="纳入模拟项" ? "原生勾选 True" :
                        label=="西校区" ? "校区 西校区" : "时段 下午班"),"Selection notification missing: "+label);
                }
                w.Act(Control(page,"原生文本"),"set_text","原生测试");
                Press(w,"汇总结果");
                Check(((string)ReadMixed(w)["text"]).Contains("原生汇总 原生测试 西校区 下午班"),"Native output mismatch");
                Press(w,"更新选项");
                string changed=Control(ReadMixed(w),"东校区");
                Fails(()=>w.Act(changed,"invoke","",()=>{Thread.Sleep(2000); return true;}),"stale");
                page=ReadMixed(w);
                Check(((string)page["text"]).Contains("已更新选项") && Equals(MixedItem(page,"南校区")["value"],"未选中") &&
                    Equals(MixedItem(page,"西校区")["value"],"已选中"),"Stale option reached replacement");
                Console.WriteLine("PASS "+w.ExecutionIdentity+" native list, dropdown, checkbox, parent notification and replaced option denied");
                MixedBranches(w);
            }
        }

        private static void MixedMcp(string target)
        {
            var options=OptionsFor(target);
            options.ManagedDrawing=true;
            using(var owner=new Coordinator())
            using(var server=new AccessServer(owner))
            {
                owner.Start(options);
                var w=owner.State().Space;
                Check(SpinWait.SpinUntil(()=>server.Available,3000),"No private MCP server");
                using(var watch=new UsageSample.ForegroundCheck(w))
                using(var client=new Client())
                {
                    var request=client.Tool("request_access",new { mode="application",purpose="核对混合表单",require_agent=true,
                        permissions=new[]{"read","interact"},duration_minutes=2 });
                    string code=(string)request["code"];
                    var inspect=new { workspace_id=w.Id, offset=0 };
                    Denied(client.Raw("inspect_controls",inspect),"awaiting_approval");
                    owner.Authorize(code,Rights.Read,false);
                    var page=client.Tool("inspect_controls",inspect);
                    var denied=new { workspace_id=w.Id, control_id=Control(page,"展开 · 轮次") };
                    Denied(client.Raw("invoke_control",denied),"not_granted");
                    owner.Authorize(code,Rights.Read|Rights.Interact,false);
                    Denied(client.Raw("invoke_control",denied),"inspect_required");
                    page=client.Tool("inspect_controls",inspect);
                    Check(Equals(MixedItem(page,"上午班")["value"],"已选中") && !Shows(page,"轮次 › 任务组"),"Denied change");
                    foreach(var branch in new[]{"展开 · 轮次","展开 · 轮次 › 任务组","轮次 › 任务组 › 验收表","折叠 · 轮次"})
                    {
                        var act=new {workspace_id=w.Id,control_id=Control(page,branch)};
                        client.Tool("invoke_control",act);
                        Denied(client.Raw("invoke_control",act),"inspect_required");
                        page=client.Tool("inspect_controls",inspect);
                        if (branch=="轮次 › 任务组 › 验收表")
                            Check(((string)page["text"]).Contains("目录选择 验收表"),"MCP native tree selection");
                    }
                    Check(!Shows(page,"轮次 › 任务组") && Shows(page,"展开 · 轮次"),"Stale tree controls in MCP");
                    var apply=new { workspace_id=w.Id, control_id=Control(page,"下午班") };
                    client.Tool("invoke_control",apply);
                    Denied(client.Raw("invoke_control",apply),"inspect_required");
                    var updated=client.Tool("inspect_controls",inspect);
                    Check(((string)updated["text"]).Contains("时段 下午班"),"MCP native selection not applied");
                    var wpf=new { workspace_id=w.Id, control_id=Control(updated,"计算机网络") };
                    owner.Pause(true);
                    Denied(client.Raw("invoke_control",wpf),"paused");
                    owner.Pause(false);
                    Denied(client.Raw("invoke_control",wpf),"inspect_required");
                    updated=client.Tool("inspect_controls",inspect);
                    client.Tool("invoke_control",new { workspace_id=w.Id, control_id=Control(updated,"计算机网络") });
                    var result=client.Tool("inspect_controls",inspect);
                    Check(Equals(MixedItem(result,"计算机网络")["value"],"已选中"),"MCP selection readback");
                    client.Tool("revoke_permission",new {workspace_id=w.Id,permission="interact"});
                    Denied(client.Raw("invoke_control",new {workspace_id=w.Id,control_id=Control(result,"审核打印")}),"not_granted");
                    Denied(client.Raw("invoke_control",new {workspace_id=w.Id,control_id=Control(result,"展开 · 轮次")}),"not_granted");
                    Denied(client.Raw("capture_workspace",new {workspace_id=w.Id}),"not_granted");
                    Check(Equals(MixedItem(client.Tool("inspect_controls",inspect),"审核打印")["value"],"未选中"),
                        "Revoked WPF control changed");
                    client.Tool("revoke_permission",new {workspace_id=w.Id,permission="all"});
                }
                owner.Stop("结束测试");
                Check(!owner.State().CleanupFailed,"Mixed task not cleaned");
                Console.WriteLine("PASS real test-only MCP, separate read/interact, approval, pause, stale list, no capture, revoke and cleanup");
            }
        }

        internal static int Mixed()
        {
            var account=AgentIdentity.Load();
            using(var tree=new AgentFolder(account.Sid,Guid.NewGuid(),Guid.NewGuid(),true))
            {
                const string file="FixtureMixed.exe";
                string target=Path.Combine(tree.Root,file);
                using(var source=File.OpenRead(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,file)))
                using(var copy=new FileStream(target,FileMode.CreateNew,FileAccess.Write)) source.CopyTo(copy);
                MixedTarget(target,true);
                MixedTarget(target,false);
                MixedMcp(target);
            }
            return 0;
        }
    }
}
