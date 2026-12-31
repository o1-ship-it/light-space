using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal static partial class ApplicationTests
    {
        // Explicit --network-canvas only. Fixed English UI, dedicated material,
        // two fresh applications. The stdio client has no access to the station.
        // This is a real application test with scripted approvals, not acceptance.
        private sealed class NetworkCanvas
        {
            private const string Main="Cisco Packet Tracer", Table="Workspace List", Device="Add Device", Link="Add Link";
            private const string Cable="Copper Cross-Over", Port="FastEthernet0";
            private const string ShowList="View the workspace as a tabular list of devices and links.";
            private readonly Client client;
            private readonly string id;
            private readonly Func<Map> inspect;
            private readonly Func<Map[]> windows;
            private readonly string path;
            private Coordinator reviewer;
            private bool pointer,keyboard;
            private string ticket;
            private Size size;
            private readonly string evidence;

            internal NetworkCanvas(Client c,string workspace,Func<Map> read,Func<Map[]> list,string file,string folder)
            {
                client=c;
                id=workspace;
                inspect=read;
                windows=list;
                path=file;
                evidence=folder;
            }

            private static Map[] Controls(Map page) { return ((object[])page["controls"]).Cast<Map>().ToArray(); }

            private static bool Live(Map w)
            {
                return Equals(w["enabled"],true) && Equals(w["primary_process"],true);
            }

            // Select by a fresh unambiguous application-window token. No title
            // search outside the task. Never retry a command after dispatch.
            private Map Select(string expected)
            {
                var win=windows().Single(w=>Live(w) && Equals(w["title"],expected));
                if (!Equals(win["selected"],true))
                    client.Tool("select_app_window",new {workspace_id=id,window_id=win["window_id"]});
                var page=inspect();
                Check(Equals(page["title"],expected),"Window changed");
                return page;
            }

            private void Push(Map page,string label)
            {
                var button=Controls(page).Single(r=>Equals(r["action"],"invoke") &&
                    Equals(r["role"],"button") && Equals(r["name"],label));
                client.Tool("invoke_control",new {workspace_id=id,control_id=button["control_id"]});
                Thread.Sleep(720);
            }

            private string Output(string label) { return Path.Combine(evidence,label+".png"); }

            private void Frame(string label,bool canvas=false)
            {
                Thread.Sleep(1160);
                var response=client.Raw("capture_workspace",new {workspace_id=id,canvas_only=canvas});
                var parts=(object[])response["content"];
                if (Equals(Wire.Field(response,"isError"),true))
                    throw new InvalidOperationException(label+" "+(string)((Map)parts[0])["text"]);
                Check(parts.Length==2 && Equals(((Map)parts[1])["mimeType"],"image/png"),"No application PNG");
                var fields=Wire.Decode((string)((Map)parts[0])["text"]);
                Check(Equals(fields["quality"],canvas ? "Qt · 场景画布" : "Qt · 窗口客户区"),"Wrong capture scope");
                ticket=(string)Wire.Field(fields,"frame_id");
                Check(pointer ? LiveCommon.IsId(ticket) : !fields.ContainsKey("frame_id"),"Wrong ticket scope");
                var png=AgentProtocol.Bytes(((Map)parts[1])["data"],8*1024*1024);
                using (var memory=new MemoryStream(png))
                using (var image=new Bitmap(memory))
                {
                    size=image.Size;
                    Check(AgentProtocol.FitsFrame(size.Width,size.Height) && Equals(fields["width"],size.Width) &&
                        Equals(fields["height"],size.Height),"PNG geometry");
                }
                using (var output=new FileStream(Output(label),FileMode.CreateNew,FileAccess.Write))
                    output.Write(png,0,png.Length);
                Console.WriteLine("Qt PNG {0} {1}x{2}",label,size.Width,size.Height);
            }

            private void Click(int x,int y)
            {
                client.Tool("app_pointer",new {workspace_id=id,frame_id=ticket,gesture="click",x,y,to_x=x,to_y=y});
                Thread.Sleep(530);
            }

            private static void Choice(Map page,string label,string value)
            {
                var lines=((string)page["text"]).Replace("\r","").Split('\n');
                int index=Array.IndexOf(lines,label);
                Check(index>=0 && index+1<lines.Length && lines[index+1]==value && lines.Count(s=>s==label)==1,
                    "Unverified choice field "+label);
            }

            private Map Choose(string title,string label,int x,string option,int count,int row,int width)
            {
                Check(size==new Size(title==Device ? 644 : 947,66),"Unrecognised dropdown layout");
                Click(x,32);
                var entry=windows().Single(w=>Live(w) && !Equals(w["selected"],true));
                client.Tool("select_app_window",new {workspace_id=id,window_id=entry["window_id"]});
                var options=Controls(inspect()).Where(r=>Equals(r["role"],"option")).Select(r=>(string)r["name"]).ToArray();
                Check(options.Length==count && options.Count(v=>v==option)==1 && options[row]==option,
                    "Unexpected option list");
                Frame(label);
                Check(size==new Size(width,4+18*count),"Unknown popup geometry");
                Click(width/2,11+row*18);
                return Select(title);
            }

            private void CloseIfOpen(string title)
            {
                if (windows().Any(w=>Live(w) && Equals(w["title"],title))) Push(Select(title),"Close");
            }

            private void Overview()
            {
                Thread.Sleep(1160);
                var result=client.Raw("capture_app_overview",new {workspace_id=id,layout="stack",offset=0});
                var items=(object[])result["content"];
                Check(!Equals(Wire.Field(result,"isError"),true) && items.Length==2,"Missing overview");
                var meta=Wire.Decode((string)((Map)items[0])["text"]);
                var visible=((object[])meta["windows"]).Cast<Map>().Select(m=>(string)m["title"]).ToArray();
                var layers=((object[])meta["regions"]).Cast<Map>().ToArray();
                Check(!meta.ContainsKey("frame_id") && Equals(meta["total"],3) && layers.Length==3 &&
                    new[]{Main,Table,Device}.All(s=>visible.Count(v=>v==s)==1) &&
                    layers.All(l=>Equals(l["captured"],true)),"Missing, ambiguous or actionable overview layer");
                var data=AgentProtocol.Bytes(((Map)items[1])["data"],8*1024*1024);
                using (var output=new FileStream(Output("all-windows"),FileMode.CreateNew,FileAccess.Write))
                    output.Write(data,0,data.Length);
                Console.WriteLine("PASS main, list and overlaid dialog captured without any overview ticket");
            }

            private Map AddPC(Map grid,int index)
            {
                Push(grid,Device);
                var panel=Select(Device);
                Choice(panel,"Device Type","Routers");
                Choice(panel,"Device Model","1841");
                if (index==0)
                {
                    Overview();
                    Thread.Sleep(1160);
                    Denied(client.Raw("capture_workspace",new {workspace_id=id,canvas_only=true}),"qt_canvas");
                    Console.WriteLine("PASS no fallback to full dialog when no scene is present");
                }
                Frame("device-"+index);
                panel=Choose(Device,"types-"+index,197,"End Devices",10,5,200);
                Choice(panel,"Device Type","End Devices");
                Choice(panel,"Device Model","PC-PT");
                Push(panel,"Add");
                CloseIfOpen(Device);
                return Select(Table);
            }

            private static void Endpoints(Map panel,string medium,string destination)
            {
                Choice(panel,"Media Type",medium);
                Choice(panel,"Origination Device","PC0");
                Choice(panel,"Origination Device Ports",Port);
                Choice(panel,"Destination Device",destination);
                Choice(panel,"Destination Device Ports",Port);
            }

            private static void TableRows(Map panel,params string[] expected)
            {
                var values=Controls(panel).Where(r=>Equals(r["role"],"option")).Select(r=>(string)r["name"]);
                Check(values.SequenceEqual(expected),"Unexpected device or link table");
            }

            private void VerifyTable(string label,int dx)
            {
                var grid=Select(Table);
                // At this size the provider clips the last Y/status columns.
                // The canvas pixels independently verify the second indicator.
                TableRows(grid,"PC0","PC-PT","On",(319+dx).ToString(),"PC1","PC-PT","On",(99+dx).ToString(),
                          Cable,"PC0:"+Port,"Green","PC1:"+Port);
                Frame(label);
            }

            private void DrawNetwork()
            {
                var blank=Select(Main);
                Push(blank,ShowList);
                var grid=Select(Table);
                TableRows(grid);
                Frame("empty-list");
                grid=AddPC(inspect(),0);
                TableRows(grid,"PC0","PC-PT","On","99");
                Select(Main);
                Frame("single",true);
                Check(size.Width>760 && size.Width<4096 && size.Height>400,"Unsupported test canvas");
                using (var image=new Bitmap(Output("single")))
                {
                    int solid=0;
                    for (int y=85;y<118;y++)
                        for (int x=70;x<129;x++)
                            if ((image.GetPixel(x,y).ToArgb()&0xffffff)!=0xffffff) solid++;
                    Check(solid>800 && (image.GetPixel(317,217).ToArgb()&0xffffff)==0xffffff,"Missing source or occupied destination");
                }
                // Inside the full window, just OUTSIDE the captured viewport.
                Denied(client.Raw("app_pointer",new {workspace_id=id,frame_id=ticket,gesture="click",
                    x=size.Width,y=97,to_x=size.Width,to_y=97}),"point");
                var attempt=new {workspace_id=id,frame_id=ticket,gesture="drag",x=97,y=97,to_x=317,to_y=217};
                Denied(client.Raw("app_pointer",attempt),"frame_required");
                Frame("before-drag",true);
                var drag=new {workspace_id=id,frame_id=ticket,gesture="drag",x=97,y=97,to_x=317,to_y=217};
                client.Tool("app_pointer",drag);
                Denied(client.Raw("app_pointer",drag),"frame_required");
                Thread.Sleep(540);
                Frame("selected",true);
                // Packet Tracer tints a selected item. Check a blank, in-scope
                // patch before clearing selection, then compare exact pixels.
                using (var selected=new Bitmap(Output("selected")))
                {
                    for (int x=412;x<=428;x++) for (int y=302;y<=318;y++)
                        Check((selected.GetPixel(x,y).ToArgb()&0xffffff)==0xffffff,"Occupied deselect point");
                    Check((selected.GetPixel(317,217).ToArgb()&0xffffff)!=0xffffff,"No moved device");
                }
                Click(420,310);
                Frame("after-drag",true);
                using (var a=new Bitmap(Output("before-drag")))
                using (var b=new Bitmap(Output("after-drag")))
                {
                    Check(a.Size==b.Size,"Canvas resized");
                    for (int x=75;x<120;x++) for (int y=85;y<116;y++)
                        Check(a.GetPixel(x,y).ToArgb()==b.GetPixel(x+220,y+120).ToArgb() &&
                            (b.GetPixel(x,y).ToArgb()&0xffffff)==0xffffff,"PC bitmap did not move");
                }
                grid=Select(Table);
                TableRows(grid,"PC0","PC-PT","On","319");
                Console.WriteLine("PASS source, destination, movement, viewport bounds and ticket consumption");
                grid=AddPC(grid,1);
                TableRows(grid,"PC0","PC-PT","On","319","PC1","PC-PT","On","99");
                Push(grid,Link);
                var links=Select(Link);
                Endpoints(links,"Console","PC0");
                Frame("cable");
                links=Choose(Link,"media",214,Cable,10,2,213);
                Endpoints(links,Cable,"PC0");
                Frame("ethernet");
                links=Choose(Link,"destination",525,"PC1",2,1,73);
                Endpoints(links,Cable,"PC1");
                Push(links,"Connect");
                Thread.Sleep(450);
                CloseIfOpen(Link);
                VerifyTable("linked",0);
                Select(Main);
                Frame("connected",true);
                Scene("connected",0);
            }

            // A real, fixed 8.2.2 English UI in a new, offline simulation.
            // Use only the public application tools and dedicated test data.
            private void AddressTask(bool reopen)
            {
                var where=new {workspace_id=id};
                Denied(client.Raw("list_key_targets",where),"not_granted");
                var rights=Rights.Read|Rights.View|Rights.Pointer|Rights.Interact|Rights.Keyboard;
                var request=client.Tool("request_access",new {workspace_id=id,mode="application",
                    execution_mode="independent",require_agent=true,permissions=Coordinator.Names(rights),
                    one_frame=false,duration_minutes=2,purpose=reopen ?
                        "进入临时模拟器两台虚拟电脑的本地表单，核对存档中的 IPv4 地址和子网掩码" :
                        "仅配置本次离线拓扑中两台模拟电脑的文档示例 IPv4 地址和子网掩码"});
                reviewer.Authorize((string)request["code"],rights,false);
                pointer=true;
                string main=reopen ? (string)windows().Single(w=>Live(w) &&
                    ((string)w["title"]).Contains(Path.GetFileName(path)))["title"] : Main;
                Address(main,reopen,0);
                Address(main,reopen,1);
                client.Tool("revoke_permission",new {workspace_id=id,permission="keyboard"});
                Denied(client.Raw("list_key_targets",where),"not_granted");
                if (reopen)
                {
                    client.Tool("revoke_permission",new {workspace_id=id,permission="pointer"});
                    pointer=false;
                    var stale=new {workspace_id=id,frame_id=ticket,gesture="click",x=88,y=93,to_x=88,to_y=93};
                    Denied(client.Raw("app_pointer",stale),"not_granted");
                    TestConnection(main);
                }
            }

            // Compare only the inspected table cells in the simulator.
            // No interpretation of monochrome success flags or tool receipts.
            private static void VerifyPdu(string evidence,bool delivered)
            {
                using (var image=new Bitmap(evidence))
                {
                    Check(image.Size==new Size(2560,1334),"Unexpected test surface for the PDU table");
                    Action<int,int,int,int,string,string> region=(l,t,r,b,expected,name)=>{
                        var data=new byte[(r-l)*(b-t)*3];
                        int i=0;
                        for(int y=t;y<b;y++) for(int x=l;x<r;x++)
                        {
                            var pixel=image.GetPixel(x,y);
                            Check(pixel.A==255,"Transparent PDU evidence");
                            data[i++]=pixel.R;
                            data[i++]=pixel.G;
                            data[i++]=pixel.B;
                        }
                        using(var hash=System.Security.Cryptography.SHA256.Create())
                            Check(BitConverter.ToString(hash.ComputeHash(data)).Replace("-","")==expected,
                                "Unverified PDU table pixels for "+name);
                    };
                    region(1195,1221,1514,1249,"CF5BC8398754F0AAE4E68926D7859D5C106C7CFECA64D270C88FB8AB6A7FE7FC","headers");
                    region(1195,1250,1292,1270,delivered ?
                        "C73A1904663FE63A8E609F49EBFD3D484E1535FEF34B96B15F6381C51F35B3D1" :
                        "B73F195E4B2D75E1D221A110BF0B62029075C05FF6B8922454F49AF028FF7B40","Successful");
                    region(1292,1250,1359,1270,delivered ?
                        "DCE1CB1EDD99E29E2BB6E6B6E121671E17194DDEC104C384F6C9B3904976C0C1" :
                        "462BC54EBC70F258782E766D8B7BE8625A1A11680F883B7C343BB17CA0AAD91C","PC0 source");
                    region(1359,1250,1458,1270,delivered ?
                        "0D8FA2FB1E226EB5E16B52E2C0928FD63DEB02D37C30F60BD8A4A9EBE4E704BD" :
                        "67F63BFE61C03A0AA1E513E7D30A676EC8961E96930CD96A591D795F6A26AEE5","PC1 destination");
                    region(1458,1250,1514,1270,delivered ?
                        "0212F98A279D1B6E8EFDA5CC1342EC41DA7DEA5D939F0A624FFE8846A0D243C1" :
                        "E6589BE1674B732F665C8C135BD06375B7E1C322207CD7906A28B5BD548F5686","ICMP");
                }
            }

            private void TestConnection(string main)
            {
                const string label="Add Simple PDU (P)";
                Func<Map> command=()=>Controls(Select(main)).Single(row=>Equals(row["role"],"checkbox") &&
                    Equals(row["name"],label) && Equals(Wire.Field(row,"press_candidate"),true));
                var tool=command();
                Check(Equals(tool["value"],"未选中"),"Simple PDU was already selected");
                Denied(client.Raw("press_app_control",new {workspace_id=id,control_id=tool["control_id"]}),"not_granted");
                var more=client.Tool("request_access",new {workspace_id=id,mode="application",execution_mode="independent",
                    require_agent=true,permissions=new[]{"read","interact","view","pointer","press"},one_frame=false,
                    duration_minutes=2,purpose="仅在重开的离线模拟拓扑中验证两台模拟电脑之间的连通性"});
                reviewer.Authorize((string)more["code"],Rights.Read|Rights.View|Rights.Interact|Rights.Pointer|Rights.Press,false);
                pointer=true;
                Frame("pdu-before");
                VerifyPdu(Output("pdu-before"),false);
                var press=new {workspace_id=id,control_id=command()["control_id"]};
                client.Tool("press_app_control",press);
                Thread.Sleep(580);
                Check(Equals(command()["value"],"已选中"),"Simple PDU was not selected");
                client.Tool("revoke_permission",new {workspace_id=id,permission="press"});
                Denied(client.Raw("press_app_control",press),"not_granted");
                Frame("pdu-initial",true);
                Frame("pdu-source",true);
                Scene("pdu-source",-1);
                Click(316,217);
                Check(Equals(command()["value"],"已选中"),"Not waiting for the second simulated PC");
                Frame("pdu-in-progress",true);
                Frame("pdu-destination",true);
                Click(96,97);
                Thread.Sleep(1600);
                Check(Equals(command()["value"],"未选中"),"Not back in selection mode");
                client.Tool("revoke_permission",new {workspace_id=id,permission="pointer"});
                pointer=false;
                Frame("pdu-answer");
                VerifyPdu(Output("pdu-answer"),true);
                Frame("pdu-confirmed");
                VerifyPdu(Output("pdu-confirmed"),true);
                Console.WriteLine("PASS reopened offline simulation. Empty table -> Successful PC0 to PC1 ICMP, two pixel readbacks");
            }

            private void Address(string main,bool reopen,int index)
            {
                string pc="PC"+index;
                string stage=(reopen?"loaded-":"set-")+pc;
                const string mask="255.255.255.0";
                string address=index==0?"192.0.2.10":"192.0.2.11";
                Select(main);
                Frame(stage+"-settle",true);
                Frame(stage+"-target",true);
                int x=(index==0?317:97)-(reopen?1:0);
                int y=index==0?217:97;
                using (var icon=new Bitmap(Output(stage+"-target")))
                using (var last=new Bitmap(Output(stage+"-settle")))
                {
                    Check(icon.Size==last.Size && (icon.GetPixel(x,y).ToArgb()&0xffffff)!=0xffffff,"Missing intended PC");
                    for (int u=x-14;u<=x+14;u++) for (int v=y-12;v<=y+12;v++)
                        Check(icon.GetPixel(u,v).ToArgb()==last.GetPixel(u,v).ToArgb(),"Unstable simulated device");
                }
                Click(x,y);
                var tab=Controls(Select(pc)).Single(row=>Equals(row["role"],"tab") && Equals(row["name"],"Desktop"));
                if (Equals(tab["value"],"未选中"))
                {
                    client.Tool("invoke_control",new {workspace_id=id,control_id=tab["control_id"]});
                    Thread.Sleep(480);
                }
                Check(Controls(Select(pc)).Any(row=>Equals(row["role"],"tab") && Equals(row["name"],"Desktop") &&
                    Equals(row["value"],"已选中")),"Did not reach the simulated desktop");
                Frame(stage+"-desktop");
                Check(size==new Size(700,650),"Unexpected simulator UI scale");
                using (var icons=new Bitmap(Output(stage+"-desktop")))
                    Check((icons.GetPixel(88,133).ToArgb()&0xffffff)==0x52bdd4 &&
                        (icons.GetPixel(90,212).ToArgb()&0xffffff)==0x0d274d,"Unexpected IP Configuration tile");
                Click(88,93);
                Select(pc);
                Frame(stage+"-before");
                if (!reopen)
                {
                    Check(AddressBox(176,"")!=null && AddressBox(209,"")!=null,"Nonempty IP fields");
                    FillAddress(176,address);
                    FillAddress(209,mask);
                }
                Check(AddressBox(176,address)!=null && AddressBox(209,mask)!=null,"Address or mask did not persist in "+pc);
                Frame(stage+"-ip");
                if (reopen)
                {
                    using (var original=new Bitmap(Output("set-"+pc+"-ip")))
                    using (var loaded=new Bitmap(Output(stage+"-ip")))
                    using (var different=new Bitmap(Output("set-"+(index==0?"PC1":"PC0")+"-ip")))
                    {
                        int changed=0,ink=0;
                        for (int a=238;a<637;a++) for (int b=176;b<233;b++)
                        {
                            var color=loaded.GetPixel(a,b).ToArgb();
                            Check(color==original.GetPixel(a,b).ToArgb(),"Reloaded form pixels changed");
                            if (color!=different.GetPixel(a,b).ToArgb()) changed++;
                            if (a>=241 && a<370 && b>179 && b<197 && (color&0xffffff)<0x888888) ink++;
                        }
                        Check(changed>=15 && ink>60,"Indistinguishable device forms");
                        Console.WriteLine("Form pixels identical on reload, other PC differs at {0} pixels",changed);
                    }
                }
                Console.WriteLine("{0} {1} {2} / {3}",reopen?"Read back":"Entered",pc,address,mask);
                // Close the simulated utility via its own client-area X.
                // Do not close an application window or use a system shortcut.
                Click(636,62);
                Select(pc);
                Frame(stage+"-closed");
            }

            private Map AddressBox(int y,string expected)
            {
                var fields=((object[])client.Tool("list_key_targets",new {workspace_id=id})["targets"]).Cast<Map>().ToArray();
                var row=fields.Single(r=>Equals(r["x"],237) && Equals(r["y"],y) &&
                    Equals(r["width"],400) && Equals(r["height"],24) && Equals(r["role"],"text"));
                if (!Equals(row["preview"],expected) || !Equals(row["length"],expected.Length)) return null;
                return row;
            }

            private void FillAddress(int y,string value)
            {
                if (AddressBox(y,value)!=null) return;
                var empty=AddressBox(y,"");
                Check(empty!=null,"Not an empty synthetic field");
                var write=new {workspace_id=id,target_id=empty["target_id"],key="insert_text",value};
                Check(Equals(client.Tool("app_key",write)["verified"],true),"Qt insert failed");
                Thread.Sleep(380);
                Check(AddressBox(y,value)!=null,"Readback did not match");
            }

            private void Scene(string label,int dx)
            {
                using (var image=new Bitmap(Output(label)))
                {
                    Check(image.Width>=400 && image.Height>=300,"Wrong diagram size");
                    int left=0,right=0,wire=0;
                    for (int x=121;x<293;x++) for (int y=91;y<235;y++)
                    {
                        var color=image.GetPixel(x+dx,y);
                        if (color.G>color.R+55 && color.G>color.B+55)
                        {
                            if (x<209) left++; else right++;
                        }
                        if (color.R<45 && color.G<45 && color.B<45) wire++;
                    }
                    Check(left>=80 && right>=80 && wire>220,"Missing cable or green endpoint");
                }
            }

            private void VerifyReload(bool configured)
            {
                // The tested version reports X=318/98 after file load instead
                // of 319/99 before save. Record that difference, check the
                // entire diagram at this exact offset, never fit an arbitrary
                // shift, ignore changed pixels or infer success from the title.
                const int dx=-1;
                // On the first read after loading an addressed network, the
                // port status can still be pulsing. Keep this initial evidence
                // and require the same exact 69,075 pixels after settling.
                if (configured)
                {
                    Frame("initial-reload",true);
                    Scene("initial-reload",dx);
                    Thread.Sleep(3800);
                }
                Frame("restored",true);
                Scene("restored",dx);
                using (var a=new Bitmap(Output("connected")))
                using (var b=new Bitmap(Output("restored")))
                {
                    Check(a.Size==b.Size,"Restored canvas changed size");
                    for (int x=55;x<362;x++) for (int y=60;y<285;y++)
                        Check(a.GetPixel(x,y).ToArgb()==b.GetPixel(x+dx,y).ToArgb(),"Restored diagram changed");
                }
                Push(inspect(),ShowList);
                VerifyTable("restored-list",dx);
                Console.WriteLine("Reopened diagram X -1, Y 0, both indicators green. All 69075 aligned pixels match.");
            }

            private string Digest()
            {
                Check((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))==0,
                    "Replaced test document");
                using (var stream=File.OpenRead(path))
                {
                    Check(stream.Length>128 && stream.Length<4194304,"Unexpected topology size");
                    return ApplicationJob.Digest(stream);
                }
            }

            private static Map FileField(Map dialog)
            {
                return Controls(dialog).Single(r=>Equals(r["action"],"set_text") && Equals(r["name"],"File name:"));
            }

            private void GrantMenu(bool opening)
            {
                string[] scopes=opening ? new[]{"read","interact","menu","view"} : new[]{"read","interact","menu"};
                var args=new Map {{"workspace_id",id},{"mode","application"},{"execution_mode","independent"},
                    {"require_agent",true},{"permissions",scopes},{"duration_minutes",2},
                    {"purpose",opening ? "通过文件菜单重开本次临时测试拓扑，核对设备和连线" : "通过文件菜单保存到本次临时测试目录"}};
                if (opening) args["one_frame"]=false;
                var more=client.Tool("request_access",args);
                reviewer.Authorize((string)more["code"],Rights.Read|Rights.Menu|Rights.Interact|
                    (opening ? Rights.View : Rights.None),false);
            }

            private Map MenuButton(bool opening)
            {
                var list=(object[])client.Tool("list_app_commands",new {workspace_id=id})["commands"];
                string path=opening ? "File›Open..." : "File›Save";
                return list.Cast<Map>().Single(r=>Equals(r["shortcut"],opening ? "ctrl+o" : "ctrl+s") &&
                    ((string)r["label"]).Replace("&","").Replace(" ","")==path);
            }

            private void ViaMenu(bool opening)
            {
                var where=new {workspace_id=id};
                if (!opening)
                {
                    client.Tool("revoke_permission",new {workspace_id=id,permission="view"});
                    Check((reviewer.State().Rights & (Rights.Pointer|Rights.View))==0,"Pointer survived view release");
                    Denied(client.Raw("capture_workspace",where),"not_granted");
                }
                Denied(client.Raw("list_app_commands",where),"not_granted");
                GrantMenu(opening);
                var first=MenuButton(opening);
                var stale=new {workspace_id=id,command_id=first["command_id"]};
                client.Tool("revoke_permission",new {workspace_id=id,permission="menu"});
                Denied(client.Raw("invoke_app_command",stale),"not_granted");
                GrantMenu(opening);
                Denied(client.Raw("invoke_app_command",stale),"commands_required");
                Check(windows().All(w=>!Equals(w["title"],opening?"Open File":"Save File")),"Unexpected dialog");
                var current=MenuButton(opening);
                Check(!Equals(current["command_id"],first["command_id"]),"Reissued ticket");
                var command=new {workspace_id=id,command_id=current["command_id"]};
                client.Tool("invoke_app_command",command);
                Denied(client.Raw("invoke_app_command",command),"commands_required");
                Thread.Sleep(820);
                client.Tool("revoke_permission",new {workspace_id=id,permission="menu"});
                Console.WriteLine("PASS menu missing grant, revoked ID, fresh grant and one-shot dispatch");
            }

            private void EditFileName(Map picker,bool opening)
            {
                const string draft="Name-to-replace.pkt";
                var where=new {workspace_id=id};
                client.Tool("set_control_text",new {workspace_id=id,control_id=FileField(picker)["control_id"],value=draft});
                Thread.Sleep(320);
                Check(Equals(FileField(inspect())["value"],draft),"Draft not in the intended field");
                Denied(client.Raw("list_key_targets",where),"not_granted");
                var rights=Rights.Read|Rights.Interact|Rights.Keyboard|(opening ? Rights.View : Rights.None);
                Action grant=delegate {
                    var args=new Map {{"workspace_id",id},{"mode","application"},{"execution_mode","independent"},
                        {"require_agent",true},{"permissions",Coordinator.Names(rights)},{"duration_minutes",2},
                        {"purpose","仅在本次临时拓扑的文件名框中全选并替换，完成后释放键盘权限"}};
                    if (opening) args["one_frame"]=false;
                    var more=client.Tool("request_access",args);
                    reviewer.Authorize((string)more["code"],rights,false);
                };
                Func<Map> field=()=>{
                    var rows=(object[])client.Tool("list_key_targets",where)["targets"];
                    return rows.Cast<Map>().Single(r=>Equals(r["role"],"text") && Equals(r["preview"],draft));
                };
                grant();
                var old=new {workspace_id=id,target_id=field()["target_id"],key="ctrl+a",value=""};
                client.Tool("revoke_permission",new {workspace_id=id,permission="keyboard"});
                Denied(client.Raw("app_key",old),"not_granted");
                grant();
                Denied(client.Raw("app_key",old),"keys_required");
                var command=new {workspace_id=id,target_id=field()["target_id"],key="ctrl+a",value=""};
                Check(Equals(client.Tool("app_key",command)["verified"],true),"Qt selection not verified");
                Denied(client.Raw("app_key",command),"keys_required");
                var item=field();
                Check(Equals(item["selection_start"],0) && Equals(item["selection_end"],draft.Length),"Wrong selection");
                var replace=new {workspace_id=id,target_id=item["target_id"],key="insert_text",value=path};
                Check(Equals(client.Tool("app_key",replace)["verified"],true),"Qt edit not verified");
                client.Tool("revoke_permission",new {workspace_id=id,permission="keyboard"});
                Denied(client.Raw("list_key_targets",where),"not_granted");
                Console.WriteLine("PASS separate keyboard scope, stale IDs, Qt selection and replacement with readback");
            }

            private void FileDialog(string command,bool toolbar=false)
            {
                string title=command+" File";
                var main=Select(Main);
                if (reviewer==null || toolbar)
                {
                    // In the configuration test a modeless device is the
                    // active window. Address the main toolbar directly.
                    // Do not issue menu commands for an inactive document.
                    Push(main,command);
                    if (toolbar)
                    {
                        Console.WriteLine("Save via the selected main window toolbar with both device panels open");
                        client.Tool("revoke_permission",new {workspace_id=id,permission="view"});
                        Check((reviewer.State().Rights & (Rights.Pointer|Rights.View))==0,"Pointer survived view release");
                    }
                }
                else ViaMenu(command=="Open");
                Thread.Sleep(640);
                var picker=Select(title);
                if (keyboard) EditFileName(picker,command=="Open");
                else client.Tool("set_control_text",new {workspace_id=id,control_id=FileField(picker)["control_id"],value=path});
                Thread.Sleep(590);
                picker=inspect();
                string actual=(string)FileField(picker)["value"];
                Check(Equals(picker["title"],title) && String.Equals(actual.Replace('/','\\'),path,StringComparison.OrdinalIgnoreCase),
                    "File target changed");
                if (command=="Save") Check(!File.Exists(path),"Refusing to replace a file");
                Push(picker,command);
                Thread.Sleep(1480);
                var restored=windows().Single(w=>Live(w) && ((string)w["title"]).Contains(Path.GetFileName(path)));
                Select((string)restored["title"]);
            }

            internal string Run(string expectedDigest,Coordinator owner,bool edit,bool configure)
            {
                reviewer=owner;
                keyboard=edit;
                pointer=expectedDigest==null;
                var all=windows();
                Check(all.Length==1 && Live(all[0]) && Equals(all[0]["title"],Main),"Expected a clean offline workspace");
                if (expectedDigest==null)
                {
                    Check(!File.Exists(path),"Test path is not new");
                    DrawNetwork();
                    if (configure) AddressTask(false);
                    FileDialog("Save",configure);
                    Check(SpinWait.SpinUntil(()=>File.Exists(path),4500),"No .pkt file");
                    expectedDigest=Digest();
                    Console.WriteLine("Private test topology saved");
                }
                else
                {
                    Check(Digest()==expectedDigest,"File changed after shutdown");
                    FileDialog("Open");
                    VerifyReload(configure);
                    if (configure) AddressTask(true);
                    Check(Digest()==expectedDigest,"Opening changed the source document");
                }
                client.Tool("revoke_permission",new {workspace_id=id,permission="all"});
                return expectedDigest;
            }
        }
    }
}
