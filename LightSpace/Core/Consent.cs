using System;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal sealed partial class Coordinator
    {
        // Only the local confirmation button calls this overload. A stale
        // click must never prepare a replacement client's program or grant.
        private void CheckLaunchConsent(Options options,string code)
        {
            if (peer==null || peer.Approved || peer.Code!=code || peer.Request==null ||
                now()>=peer.Until || peer.Released || peer.Request.Mode!=options.Kind.ToString().ToLowerInvariant() ||
                !peer.Request.AllowsIdentity(options.UseAgent) || !peer.Request.MatchesBrowser(options) ||
                options.Kind!=SpaceKind.Application && options.Kind!=SpaceKind.Browser && options.Kind!=SpaceKind.Window)
                throw new InvalidOperationException("申请已过期或目标已变更，请重新核对。");
        }

        // Hold the old rights in escrow, blocking ALL operations during the
        // review. Only the original pipe can request changes to this task.
        private object AskChange(Connection client,Map args,long time)
        {
            if (disposed || space==null || client!=peer || client.Released || time>=until ||
                time>=client.Until || !Equals(args["workspace_id"],space.Id) || !space.Valid)
                return Wire.Failure("expired_id","仅可为当前连接的原任务申请权限变更。");
            client.Generation=epoch;
            var proposed=new Proposal(args);
            if (client.Previous!=null)
                return proposed.Matches(client.Request) ? Status(client) :
                    Wire.Failure("request_conflict","已有变更申请，请先等待确认。");
            if (!client.Approved || client.Request==null || client.Request.Mode!=proposed.Mode ||
                proposed.Mode!=space.Mode || proposed.RequireAgent!=space.IsAgent || !proposed.AllowsIdentity(space.IsAgent))
                return Wire.Failure("scope_mismatch","请保持原任务、实际执行账户和任务类型。");
            if (paused) return Deny("paused","本人已暂停，不能申请新增权限。");
            if (busy && !previewing) return Wire.Failure("busy","请等待上一步结束。");
            if ((proposed.Requested & ~space.Requestable)!=0)
                return Wire.Failure("scope_mismatch","目标或本机启动范围不支持该操作，请与本人确认。");
            if ((client.Rights & ~proposed.Requested)!=0)
                return Wire.Failure("permissions_required","请提交包含当前权限在内的完整申请。");
            if (proposed.Requested==client.Rights &&
                !(client.OneFrame && !proposed.Single && (client.Rights & Rights.View)!=0))
                return Wire.Failure("unchanged","没有新增权限。不能通过重复申请延长时间。");

            client.Previous=client.Request;
            client.Request=proposed;
            client.ChangeResult=null;
            client.OriginalUntil=client.Until;
            client.Until=Math.Min(client.Until,time+120000);
            client.Approved=false;
            client.Code=Guid.NewGuid().ToString("N").Substring(0,8).ToUpperInvariant();
            client.WindowId=Guid.NewGuid().ToString("N");
            AccessChanged();
            client.Generation=epoch;
            version++;
            Record("申请变更 · 原授权暂挂 · 待核对 "+Describe(proposed.Requested));
            return Status(client);
        }

        internal bool DeclineChange(string code)
        {
            bool ignored;
            return DeclineChange(code,out ignored);
        }

        internal bool DeclineChange(string code,out bool timedOut)
        {
            timedOut=false;
            lock(gate)
            {
                if (peer==null || peer.Code!=code || peer.Previous==null) return false;
                long at=now();
                if (at>=peer.OriginalUntil || at>=until) { Release("原授权已到期", "expired"); return false; }
                timedOut=at>=peer.Until;
                peer.Request=peer.Previous;
                peer.Previous=null;
                peer.Approved=true;
                peer.Until=peer.OriginalUntil;
                peer.ChangeResult=timedOut ? "expired" : "declined";
                peer.Code=Guid.NewGuid().ToString("N").Substring(0,8).ToUpperInvariant();
                AccessChanged();
                version++;
                Record(timedOut ? "变更申请过期 · 保留原权限和截止时间" : "未批准变更 · 保留原权限和截止时间");
                return true;
            }
        }
    }
}
