using System;
using System.Linq;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal static partial class PermissionTests
    {
        // Real stdio + local IPC. A deterministic test decision is made after
        // the worker produced a reply but before the server can release it.
        internal static int DeliveryTests()
        {
            int failures=0;
            foreach(string scenario in new[]{"approval","request","upgrade","declined","expired","timeout",
                "revoked","deadline","replacement","stale_data"})
            {
                try { DeliveryTest(scenario); Console.WriteLine("PASS status handoff "+scenario); }
                catch (Exception e)
                {
                    failures++;
                    Console.WriteLine("FAIL status handoff {0}: {1}",scenario,e.GetType().Name);
                }
            }
            return failures==0 ? 0 : 1;
        }

        private static void DeliveryTest(string scenario)
        {
            long tick=100;
            using(var owner=new Coordinator(()=>Interlocked.Read(ref tick)))
            using(var server=new AccessServer(owner))
            using(var client=new Client())
            {
                Check(SpinWait.SpinUntil(()=>server.Available,3000),"No local pipe");
                owner.Start(new Options { Kind=SpaceKind.Files, Minutes=30, SampleFiles=true, AllowOutputs=true });
                string id=owner.State().Space.Id;
                var read=new { mode="files",purpose="读取合成样本",duration_minutes=5,
                    permissions=new[]{"read"},require_agent=false };
                bool initial=scenario=="approval" || scenario=="request";
                bool amend=scenario=="upgrade" || scenario=="declined" || scenario=="expired" || scenario=="timeout";
                string code=null;
                if (scenario!="request")
                {
                    code=(string)client.Tool("request_access",read)["code"];
                    if (!initial) owner.Authorize(code,Rights.Read,false);
                    if (amend)
                    {
                        code=(string)client.Tool("request_access",new { mode="files",purpose="追加写入",
                            workspace_id=id,duration_minutes=5,permissions=new[]{"read","write"},require_agent=false })["code"];
                    }
                }
                string op=scenario=="request" ? "request_access" :
                    scenario=="stale_data" ? "list_authorized_resources" : "get_workspace_status";
                int calls=0;
                var next=new Connection();
                owner.TestBoundary=step=>{
                    if (step!="reply_"+op || Interlocked.Increment(ref calls)!=1) return;
                    if (initial) owner.Authorize(owner.State().Code,Rights.Read,false);
                    else if (scenario=="upgrade") owner.Authorize(code,Rights.Read|Rights.Write,false);
                    else if (scenario=="timeout") Interlocked.Add(ref tick,120001);
                    else if (amend)
                    {
                        lock (Field<object>(owner,"gate"))
                        {
                            if (scenario=="expired") Interlocked.Add(ref tick,120001);
                            Check(owner.DeclineChange(code),"Decision lost");
                        }
                    }
                    else if (scenario=="deadline") Interlocked.Add(ref tick,300001);
                    else if (scenario=="stale_data") { owner.Pause(true); owner.Pause(false); }
                    else
                    {
                        Check(owner.Revoke(code),"Revoke failed");
                        if (scenario=="replacement")
                        {
                            owner.Invoke(next,"request_access",Wire.Decode(Wire.Encode(read)));
                            owner.Authorize(next.Code,Rights.Read,false);
                        }
                    }
                };
                object args=scenario=="request" ? (object)read : scenario=="stale_data" ?
                    (object)new {workspace_id=id} : new {mode="files",wait_seconds=1};
                Map result;
                try { result=client.Raw(op,args); }
                finally { owner.TestBoundary=null; }
                Check(calls==1,"Unexpected poll or repeated effect");
                if (scenario=="stale_data")
                {
                    Reject(result,"expired");
                    Check(Equals(client.Tool("get_workspace_status",new {})["state"],"connected"),"Lost connection");
                    return;
                }
                bool error=Equals(Wire.Field(result,"isError"),true);
                var status=error ? new Map() : Wire.Decode(Text(result));
                var follow=client.Tool("get_workspace_status",new {});
                string state=Wire.Field(status,"state") as string;
                Console.WriteLine("{0}: first {1} then {2}",scenario,error?"error":state,follow["state"]);
                if (initial || amend)
                {
                    string change=scenario=="upgrade" ? "approved" : scenario=="declined" ? "declined" :
                        amend ? "expired" : null;
                    string[] expected=scenario=="upgrade" ? new[]{"read","write"} : new[]{"read"};
                    foreach (var snapshot in new[]{status,follow})
                        Check(Equals(Wire.Field(snapshot,"state"),"connected") && Equals(snapshot["workspace_id"],id) &&
                            Equals(Wire.Field(snapshot,"change"),change) && !snapshot.ContainsKey("code") &&
                            ((object[])snapshot["permissions"]).Cast<string>().OrderBy(x=>x).SequenceEqual(expected) &&
                            (int)snapshot["expiresIn"]<=300-(int)(tick/1000),"Incorrect decision or deadline");
                }
                else
                {
                    Check(state=="disconnected" && status.Count==2 && Equals(status["reason"],
                        scenario=="deadline" ? "expired" : "revoked") && follow.Count==1 &&
                        Equals(follow["state"],"disconnected"),"Old connection received data");
                    if (scenario=="replacement") Check(next.Approved && !next.Released,"Next connection changed");
                }
            }
        }
    }
}
