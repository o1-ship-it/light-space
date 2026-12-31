using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // An untrusted suggestion, never a grant. Bound to one code for its entire lifetime.
    internal sealed class Proposal
    {
        internal readonly string Purpose, Mode, AppName, StartUrl, ExecutionMode, BrowserEngine;
        internal readonly int Minutes;
        internal readonly Rights Requested;
        internal readonly bool Single, RequireAgent, PublicHttps;

        internal Proposal(Map args)
        {
            Purpose = ((string)args["purpose"]).Trim();
            Mode = (string)args["mode"];
            ExecutionMode = Wire.Field(args,"execution_mode") as string;
            AppName = Wire.Field(args,"app_name") as string;
            StartUrl = Wire.Field(args,"start_url") as string;
            BrowserEngine = Wire.Field(args,"browser_engine") as string;
            PublicHttps = Equals(Wire.Field(args,"network_scope"),"public_https");
            Minutes = (int)args["duration_minutes"];
            foreach (string name in (object[])args["permissions"])
                Requested |= (Rights)Enum.Parse(typeof(Rights), name, true);
            Single = (Requested & Rights.View) != 0 && !Equals(Wire.Field(args, "one_frame"), false);
            RequireAgent = Equals(Wire.Field(args, "require_agent"), true);
        }

        internal bool MatchesBrowser(Options o)
        {
            return PublicHttps==o.PublicHttps && (StartUrl==null || (o.Kind==SpaceKind.Browser && o.Engine==(BrowserEngine??"firefox") &&
                o.Pages!=null && o.Pages.Length==1 && o.Pages[0]==StartUrl));
        }

        // Legacy require_agent=false allowed a human to choose the account.
        // An explicit route pins both directions, including the current-user case.
        internal bool AllowsIdentity(bool independent)
        {
            if (ExecutionMode == null) return !RequireAgent || independent;
            if (Mode == "window") return ExecutionMode=="shared_window" && !independent && !RequireAgent;
            return (Mode=="application" || Mode=="browser") && independent==RequireAgent &&
                ExecutionMode==(independent ? "independent" : "current_user");
        }

        internal bool Matches(Proposal other)
        {
            return other != null && PublicHttps == other.PublicHttps && BrowserEngine == other.BrowserEngine && ExecutionMode == other.ExecutionMode && AppName == other.AppName && StartUrl == other.StartUrl && Mode == other.Mode && Purpose == other.Purpose && Minutes == other.Minutes &&
                Requested == other.Requested && Single == other.Single && RequireAgent == other.RequireAgent;
        }
    }

    internal sealed class Connection
    {
        internal Proposal Request;
        // Local UI binding only. Consent codes rotate while this connection lives.
        internal readonly Guid LocalId = Guid.NewGuid();
        internal Proposal Previous;
        internal long OriginalUntil;
        internal string ChangeResult, EndReason;
        internal string Code = Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant();
        internal string WindowId = Guid.NewGuid().ToString("N");
        internal Rights Rights;
        internal bool OneFrame;
        internal long Until, LastCapture;
        internal bool Approved;
        internal int Generation;
        internal int ControlEpoch = -1;
        internal int WindowEpoch = -1;
        internal int KeyEpoch = -1;
        internal int MenuEpoch = -1;
        internal string FrameTicket;
        internal volatile bool Released;
    }

    internal sealed class Snapshot
    {
        internal Proposal Request;
        internal Workspace Space;
        internal bool Paused, Busy, Starting, Stopping, Approved, OneFrame, CleanupFailed, Changing;
        internal int Seconds, PairSeconds, GrantCapSeconds;
        internal Guid LocalId;
        internal string Code, LastStop;
        internal Rights Rights;
        internal int Version, LogVersion;
    }

    internal sealed partial class Coordinator : IDisposable
    {
        private readonly object gate = new object();
        private readonly Queue<string> log = new Queue<string>();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Timer monitor;
        private Workspace space;
        private Connection peer;
        private long until;
        private bool paused, busy, previewing, starting, stopping, disposed, cleanupFailed;
        private int previewWaiters;
        private int version, logVersion, epoch;
        private string lastStop;
        private CancellationTokenSource initializing, navigation;
        private Connection launchOwner;
        private readonly ManualResetEventSlim settled = new ManualResetEventSlim(true);
        private readonly Func<long> now;
#if LIGHTSPACE_CHECKS
        internal Action<string> TestBoundary;
#endif

        internal Coordinator(Func<long> testClock = null)
        {
            now = testClock ?? (() => clock.ElapsedMilliseconds);
            monitor = new Timer(CheckDeadlines, null, 500, 500);
        }

        internal Snapshot State()
        {
            lock (gate)
            {
                return new Snapshot
                {
                    LocalId = peer == null ? Guid.Empty : peer.LocalId,
                    Request = peer == null ? null : peer.Request,
                    Space = space, Paused = paused, Busy = busy, Starting = starting, Stopping = stopping,
                    Changing = peer != null && peer.Previous != null,
                    Approved = peer != null && peer.Approved, Code = peer == null ? null : peer.Code, LastStop = lastStop,
                    OneFrame = peer != null && peer.OneFrame, CleanupFailed = cleanupFailed,
                    Rights = peer == null ? Rights.None : peer.Rights, Version = version, LogVersion = logVersion,
                    Seconds = Seconds(until), GrantCapSeconds=Seconds(peer!=null && peer.Previous!=null ? peer.OriginalUntil : until), PairSeconds = peer == null ? 0 : Seconds(peer.Until)
                };
            }
        }

        private int Seconds(long expiry) { return (int)Math.Max(0, (expiry - now() + 999) / 1000); }

        internal void Record(string text)
        {
            lock (gate)
            {
                if (log.Count >= 200) log.Dequeue();
                log.Enqueue(DateTime.Now.ToString("HH:mm:ss") + "    " + (space == null ? "本机" : space.Id.Substring(0, 6)) + "    " + text);
                logVersion++;
            }
        }

        internal string[] History() { lock (gate) return log.Reverse().ToArray(); }

        internal void Start(Options options) { Start(options, null); }

        internal void Start(Options options, string consentCode)
        {
            if (options.Minutes < 1 || options.Minutes > 60) throw new ArgumentException("时长应为 1 到 60 分钟。");
            CancellationTokenSource startup;
            lock (gate)
            {
                if (options.PublicHttps && consentCode==null)
                    throw new InvalidOperationException("需要本人明确批准本次跨站浏览。");
                if (consentCode != null) CheckLaunchConsent(options,consentCode);
                if (disposed || starting || stopping || space != null || cleanupFailed)
                    throw new InvalidOperationException("上一个任务尚未结束。");
                if (peer != null && peer.Request != null)
                {
                    if (now() >= peer.Until)
                    {
                        Release("准备申请已过期", "expired");
                        if (consentCode!=null) throw new InvalidOperationException("启动申请已过期。");
                    }
                    else if (peer.Request.Mode != options.Kind.ToString().ToLowerInvariant() ||
                        !peer.Request.AllowsIdentity(options.UseAgent) || !peer.Request.MatchesBrowser(options))
                        throw new InvalidOperationException("所选任务或账户与申请不符。请核对目标，或先拒绝申请。");
                    else if (options.Kind==SpaceKind.Application &&
                        ((peer.Request.Requested & Rights.Press)!=0 && (!options.UseAgent || options.ManagedDrawing ||
                            !System.IO.Path.IsPathRooted(options.Program) || CodeDocument.IsCode(options.Program)) ||
                         (peer.Request.Requested & Rights.Pointer)!=0 && !options.AllowCanvas ||
                         options.UseAgent && CodeDocument.IsCode(options.Program) &&
                         (peer.Request.Requested & (Rights.Keyboard|Rights.Menu|Rights.Pointer))!=0 ||
                         options.Program==ApplicationChannel.FontSample &&
                         (peer.Request.Requested & (Rights.Interact|Rights.Pointer|Rights.Menu|Rights.Keyboard))!=0))
                        throw new InvalidOperationException("所选程序的操作范围与申请不符。请核对画面操作和只读限制。");
                }
                startup = initializing = new CancellationTokenSource(30000);
                launchOwner = consentCode==null ? null : peer;
                starting = true;
                settled.Reset();
                version++;
            }
            Workspace created = null;
            try
            {
                created = new Workspace(options, startup.Token);
                lock (gate)
                {
                    if (disposed || stopping) throw new OperationCanceledException("任务启动已取消。");
                    if (startup.IsCancellationRequested) throw new TimeoutException("任务启动超时，请检查输入或稍后重试。");
                    if (consentCode != null) CheckLaunchConsent(options,consentCode);
                    if (peer != null)
                    {
                        if (now() >= peer.Until)
                        {
                            Release("准备申请已过期", "expired");
                            if (consentCode!=null) throw new OperationCanceledException("启动申请已过期。");
                        }
                        else if (peer.Request == null || peer.Request.Mode != created.Mode ||
                            !peer.Request.AllowsIdentity(created.IsAgent) || (peer.Request.Requested & ~created.Available) != 0)
                            throw new InvalidOperationException("所选程序或操作范围与申请不符，请重新选择或拒绝申请。");
                    }
                    until = now() + options.Minutes * 60000L;
                    space = created;
                    if (consentCode != null)
                    {
                        try { Authorize(consentCode, peer.Request.Requested, peer.Request.Single, peer.Request.Minutes); }
                        catch { space = null; until = 0; throw; }
                    }
                    created = null;
                    paused = false;
                    busy = previewing = false;
                    AccessChanged();
                    starting = false;
                    initializing = null;
                    launchOwner = null;
                    lastStop = null;
                    version++;
                    settled.Set();
                    Record("启动" + Workspace.Label(space.Kind) + (space.IsAgent ? " · 独立账户" : " · 当前账户") +
                        " · " + options.Minutes + " 分钟");
                }
            }
            catch (Exception error)
            {
                if (created != null) Cleanup(created);
                bool cancelled;
                lock (gate)
                {
                    cancelled = stopping || disposed;
                    initializing = null;
                    launchOwner = null;
                    Record("任务启动未完成");
                    starting = false;
                    stopping = false;
                    version++;
                    settled.Set();
                }
                if (!cancelled && error is OperationCanceledException && startup.IsCancellationRequested)
                    throw new TimeoutException("任务启动超时，请稍后再试。");
                throw;
            }
            finally { startup.Dispose(); }
        }

        private void CheckDeadlines(object unused)
        {
            Workspace expired = null, invalid = null;
            lock (gate)
            {
                if (disposed) return;
                if (space != null && now() >= until) expired = space;
                else if (space != null && !space.Valid) invalid = space;
                else if (peer != null && now() >= peer.Until)
                {
                    if (peer.Previous != null && now() < peer.OriginalUntil) DeclineChange(peer.Code);
                    else Release(peer.Approved ? "授权到期，已断开助手，本地任务继续" : "连接请求已过期", "expired");
                }
            }
            if (expired != null) Stop("任务到期，自动结束", expired);
            if (invalid != null) Stop(invalid.Kind == SpaceKind.Window ?
                "原窗口已关闭、隐藏或改名，已停止共享，请重新选择。" :
                "任务进程已退出，已撤销授权。", invalid);
        }

        private void Cleanup(Workspace old)
        {
            try { old.Dispose(); }
            catch (Exception ex)
            {
                lock (gate) cleanupFailed = true;
                // Never record paths or arbitrary exception text from the application.
                var cause=ex.GetBaseException();
                string boundary=old.Kind==SpaceKind.Reader && !old.IsAgent && cause is System.IO.IOException ?
                    "浏览器临时配置" : "任务资源";
                Record(boundary+"清理未确认（"+cause.GetType().Name+"），请退出轻境后检查任务进程");
            }
        }

        internal void Stop(string reason, Workspace expected = null)
        {
            Workspace old;
            System.Threading.Tasks.Task pendingCleanup;
            lock (gate)
            {
                if (expected != null && expected != space) return;
                if (stopping) return;
                if (starting && space == null)
                {
                    stopping = true;
                    version++;
                    initializing.Cancel();
                    return;
                }
                if (space == null) return;
                stopping = true;
                settled.Reset();
                if (peer != null) Release("已撤销连接授权");
                Record(reason);
                lastStop = reason;
                old = space;
                pendingCleanup = projectCleanup == null ? null : projectCleanup.Task;
                if (program != null) program.Cancel();
                space = null;
                until = 0;
                paused = busy = previewing = false;
                version++;
                AccessChanged();
            }
            Cleanup(old);
            // Wait outside gate. The one-shot worker has its own job, independent
            // of the editor. A timeout cannot be reported as a clean shutdown.
            bool ready = pendingCleanup == null || pendingCleanup.Wait(15000);
            lock (gate)
            {
                if (!ready)
                {
                    cleanupFailed = true;
                    Record("程序执行器清理超时，未确认任务已完全结束");
                }
                stopping = false;
                version++;
                settled.Set();
            }
        }

        internal void Pause(bool value)
        {
            lock (gate)
            {
                if (space == null || paused == value) return;
                paused = value;
                CancelNavigation();
                AccessChanged();
                version++;
                Record(value ? "暂停助手，转为本地操作" : "已恢复助手访问");
            }
        }

        internal Func<bool> LocalTicket(Workspace expected)
        {
            lock (gate)
            {
                var issued=epoch;
                return delegate {
                    lock (gate)
                        return !disposed && !stopping && paused && space==expected && issued==epoch &&
                            now()<until && expected.Valid;
                };
            }
        }

        internal void PauseIfConnected(Workspace expected)
        {
            lock (gate)
                if (space == expected && peer != null && peer.Approved) Pause(true);
        }

        // Called with gate held. A request that waited for the local preview
        // must never outlive its original grant, including pause then resume.
        private void AccessChanged()
        {
            epoch++;
            if (peer != null)
            {
                peer.FrameTicket = null;
                peer.MenuEpoch = peer.KeyEpoch = peer.ControlEpoch = peer.WindowEpoch = -1;
            }
            ResetLabGrant();
            if (previewWaiters > 0) Monitor.PulseAll(gate);
        }

        private void CancelNavigation()
        {
            if (navigation != null)
            {
                navigation.Cancel();
                navigation = null;
            }
        }

        private void Release(string message, string reason = null)
        {
            if (peer == null) return;
            CancelNavigation();
            // Cancel only a launch bound to this exact proposal. A separately
            // started local task must not be interrupted by an unrelated client.
            if (starting && !stopping && space==null && launchOwner==peer)
            {
                stopping=true;
                initializing.Cancel();
            }
            if (space!=null && space.PublicHttps && !stopping)
            {
                var finished=space;
                finished.EndPublicNetwork();
                ThreadPool.QueueUserWorkItem(_=>Stop("跨站浏览授权结束，已关闭本次网络连接",finished));
            }
            peer.EndReason = reason;
            peer.Rights = Rights.None;
            peer.Released = true;
            peer = null;
            version++;
            AccessChanged();
            Record(message);
        }

        internal void Disconnect(Connection client)
        {
            lock (gate)
                if (peer == client && client != null) Release("连接断开，已收回授权");
        }

        internal bool CanDeliver(Connection client)
        {
            lock (gate)
                return !disposed && client == peer && !client.Released && client.Generation == epoch &&
                    now() < client.Until && (space != null ? space.Valid : !client.Approved && client.Request != null);
        }

        // Called only for a successful consent/status reply whose original
        // generation is no longer deliverable. Rebuild metadata for this pipe
        // under the same lock as the decision. Never revive a generation,
        // issue a new request, replay an operation or re-encode task contents.
        internal string LatestStatusReply(Connection client)
        {
            lock (gate)
            {
                if (disposed || client==null || client!=peer || client.Released) return null;
                long at=now();
                if (space!=null && !space.Valid) return null;
                if (space==null && client.Request==null) return null;
                if (client.Previous!=null && at>=client.Until && at<client.OriginalUntil)
                    DeclineChange(client.Code);
                if (peer!=client || client.Released) return null;
                if (at>=client.Until || space!=null && at>=until)
                {
                    Release("授权或申请已过期","expired");
                    return null;
                }
                return Wire.Encode(new { close=false, result=Status(client) });
            }
        }

        internal bool Revoke(string code)
        {
            lock (gate)
                return peer != null && peer.Code == code && RevokeConnection(peer.LocalId);
        }

        internal bool RevokeConnection(Guid localId)
        {
            string ignored;
            return RevokeConnection(localId,out ignored);
        }

        internal bool RevokeConnection(Guid localId,out string reason)
        {
            reason=null;
            lock (gate)
            {
                if (peer == null || peer.Released || peer.LocalId != localId) return false;
                bool revoke = peer.Approved || peer.Previous != null;
                // The shorter amendment deadline cannot expire a suspended original grant.
                long deadline=peer.Previous==null ? peer.Until : peer.OriginalUntil;
                long at=now();
                bool expired=at>=deadline || (space!=null && at>=until);
                reason=expired ? "expired" : revoke ? "revoked" : "declined";
                Release(expired ? "申请或授权已到期" : revoke ? "已撤销本次授权" : "已拒绝连接",reason);
                return true;
            }
        }

        internal void Authorize(string code, Rights rights, bool oneFrame, int? minutes = null, bool approveWindowControls = false)
        {
            lock (gate)
            {
                long time = now();
                if (space == null || peer == null || peer.Code != code || time >= until || time >= peer.Until)
                    throw new InvalidOperationException("请求已过期，请让助手重新连接。");
                bool upgrade = approveWindowControls && peer.Previous != null && space.Kind == SpaceKind.Window &&
                    !space.IsAgent && peer.Request != null && !peer.Request.RequireAgent &&
                    (rights & Rights.Read) != 0 && (space.Available & Rights.Read) == 0;
                if (rights == Rights.None || (rights & ~(upgrade ? space.Requestable : space.Available)) != 0 || (rights & ~Rights.Stop) == 0)
                    throw new InvalidOperationException("请先选择本次任务允许的操作。");
                if (space.PythonProject && (rights & Rights.Execute) != 0 &&
                    (peer.Previous == null && (!peer.Approved || (peer.Rights & Rights.Execute)==0) ||
                        peer.Request == null || !peer.Request.RequireAgent || (peer.Request.Requested & Rights.Execute) == 0))
                    throw new InvalidOperationException("在原编辑任务中明确追加运行权限后才能批准。");
                if ((rights & Rights.Execute) != 0 && (rights & Rights.Read) == 0)
                    throw new InvalidOperationException("提交程序需要同时允许读取材料正文和本次运行结果。");
                if ((rights & Rights.Interact) != 0 && (rights & Rights.Read) == 0)
                    throw new InvalidOperationException("操作控件需要先读取控件。请同时勾选读取，或取消操作权限。");
                const Rights prerequisites = Rights.Read | Rights.View | Rights.Interact;
                if ((rights & (Rights.Keyboard|Rights.Menu|Rights.Press)) != 0 &&
                    (peer.Request == null || (rights & (Rights.Read|Rights.Interact)) != (Rights.Read|Rights.Interact)))
                    throw new InvalidOperationException("按键、菜单和无图按下需要明确申请，并同时允许读取和操作控件。");
                if ((rights & Rights.Pointer) != 0 &&
                    (peer.Request == null || oneFrame || (rights & prerequisites) != prerequisites))
                    throw new InvalidOperationException("画面操作需要明确申请，并同时允许多次取图、读取控件和操作控件。");
                if (!space.Valid) throw new InvalidOperationException("目标已失效，请重新选择。");
                long deadline = peer.Previous != null ? peer.OriginalUntil : peer.Approved ? peer.Until : until;
                var request = peer.Request;
                if (request != null)
                {
                    if ((rights & ~request.Requested) != 0 || request.Single && (rights & Rights.View) != 0 && !oneFrame)
                        throw new InvalidOperationException("不能超出申请范围，请让助手重新申请。");
                    if (minutes.HasValue && (minutes.Value < 1 || minutes.Value > request.Minutes))
                        throw new InvalidOperationException("授权时长不能超过申请时长。");
                    deadline = Math.Min(deadline, time + (minutes ?? request.Minutes) * 60000L);
                }
                if (upgrade) space.ApproveSharedControls();
                CancelNavigation();
                if (peer.Previous != null)
                {
                    peer.Previous = null;
                    peer.ChangeResult = "approved";
                    Record("本人批准权限变更，原任务和截止时间上限保持不变");
                }
                peer.Approved = true;
                peer.Rights = rights;
                peer.WindowId = Guid.NewGuid().ToString("N");
                peer.OneFrame = oneFrame && (rights & Rights.View) != 0;
                peer.Until = deadline;
                AccessChanged();
                version++;
                Record("本机授权 · " + Describe(rights) + (peer.OneFrame ? " · 画面限一次" : "") + " · " + Seconds(deadline) + " 秒");
            }
        }

        internal static string Describe(Rights rights) { return String.Join("、", Names(rights).Select(Permission)); }

        private static string Permission(string name)
        {
            switch (name)
            {
                case "view": return "画面";
                case "read": return "读取";
                case "write": return "写入";
                case "navigate": return "翻阅";
                case "interact": return "操作控件";
                case "press": return "无图按下 Qt 复选框";
                case "pointer": return "指针操作";
                case "keyboard": return "后台按键";
                case "menu": return "菜单命令";
                case "execute": return "提交程序待审";
                case "stop": return "结束";
                default: return name;
            }
        }

        internal static string[] Names(Rights rights)
        {
            return Enum.GetValues(typeof(Rights)).Cast<Rights>().Where(r => r != 0 && (r & rights) != 0)
                .Select(r => r.ToString().ToLowerInvariant()).ToArray();
        }

        internal bool Local(Workspace expected, Action<Workspace> action, string description, bool automaticPreview = false)
        {
            lock (gate)
            {
                if (expected == null || expected != space || now() >= until) throw new InvalidOperationException("任务已结束。");
                if (automaticPreview && (paused || stopping || busy || previewWaiters > 0)) return false;
                if (busy) throw new InvalidOperationException("正在执行上一次操作，请稍后再试。");
                previewing = automaticPreview;
                busy = true;
            }
            try
            {
                action(expected);
                lock (gate)
                {
                    if (space != expected || now() >= until) throw new InvalidOperationException("任务已结束。");
                    if (description != null) Record(description);
                }
                return true;
            }
            finally { Finish(expected); }
        }

        private void Finish(Workspace expected)
        {
            lock (gate)
            {
                if (space != expected) return;
                busy = previewing = false;
                if (previewWaiters > 0) Monitor.PulseAll(gate);
                version++;
            }
        }

        private object Status(Connection client)
        {
            if (peer != client || client.Released) return Wire.Success(new { state = "disconnected" });
            if (space == null)
            {
                var prepared = client.Request;
                return Wire.Success(new { state="pending", needs_setup=true, code=client.Code,
                    mode=prepared.Mode, executionMode=prepared.ExecutionMode, app_name=prepared.AppName, start_url=prepared.StartUrl, browser_engine=prepared.BrowserEngine, network_scope=prepared.PublicHttps ? "public_https" : null, requestedPermissions=Names(prepared.Requested), durationMinutes=prepared.Minutes,
                    oneFrame=prepared.Single, requireAgent=prepared.RequireAgent, expiresIn=Seconds(client.Until),
                    hint="请告诉本人核对码、目标、时长和权限，在轻境内批准。调用 get_workspace_status 传 mode 与 wait_seconds=25 等待批准，仍 pending 可再等，断开即停。" });
            }
            if (!client.Approved)
            {
                var r = client.Request;
                if (r == null) return Wire.Success(new { state = "pending", code = client.Code, expiresIn = Seconds(client.Until) });
                return Wire.Success(new { state = "pending", code = client.Code, expiresIn = Seconds(client.Until),
                    mode = r.Mode, change = client.Previous!=null ? "pending" : null,
                    previousPermissions=client.Previous!=null ? Names(client.Rights) : null,
                    requestedPermissions = Names(r.Requested), durationMinutes = r.Minutes,
                    maxGrantSeconds = Math.Min(r.Minutes * 60, Seconds(client.Previous!=null ? client.OriginalUntil : until)), oneFrame = r.Single,
                    executionMode = r.ExecutionMode ?? space.ExecutionMode, requireAgent = r.RequireAgent });
            }
            return Wire.Success(new { state = paused ? "paused" : "connected", workspace_id = space.Id, mode = space.Mode,
                executionMode = space.ExecutionMode, executionIdentity = space.ExecutionIdentity, engine = space.Engine,
                network_scope=space.NetworkScope, permissions = Names(client.Rights), change = client.ChangeResult, expiresIn = Seconds(client.Until), oneFrame = client.OneFrame, busy });
        }

        internal object Invoke(Connection client, string name, Map args)
        {
            if (!Operation.Valid(name, args)) return Wire.Failure("invalid_arguments", "操作或参数不符合约定。");
            Workspace target;
            int generation;
            bool prepareFrame = false;
            CancellationTokenSource operation = null;
            lock (gate)
            {
                long time = now();
                if (client==peer && client.Previous!=null && time>=client.Until && time<client.OriginalUntil)
                    DeclineChange(client.Code);
                if (client==peer && time>=client.Until && !client.Released)
                    Release("授权或申请已过期", "expired");
                if (name=="request_access" && args.ContainsKey("workspace_id"))
                    return AskChange(client,args,time);
                // A setup request can only return consent metadata. No task ID,
                // program path, web address, capabilities or content are issued.
                if (space == null && !disposed && !client.Released && !cleanupFailed)
                {
                    if (name=="request_access" && Equals(Wire.Field(args,"prepare"),true) &&
                        peer==null && !starting && !stopping)
                    {
                        peer=client;
                        client.Request=new Proposal(args);
                        client.Until=time+120000;
                        version++;
                        Record("收到后台申请，等待本人选择任务并授权");
                    }
                    if (client==peer && time<client.Until)
                    {
                        client.Generation=epoch;
                        if (name=="request_access" && (args.Count==0 || !client.Request.Matches(new Proposal(args))))
                            return Wire.Failure("request_conflict","请先处理现有申请。");
                        if (name=="request_access" || name=="get_workspace_status") return Status(client);
                        if (name=="list_workspaces") return Wire.Success(new { workspaces = new object[0] });
                        return Wire.Failure("awaiting_approval","请等待本人选择任务并批准。");
                    }
                }
                if (client.Released || space == null || disposed || time >= until)
                {
                    client.Released = true;
                    return Wire.Failure("no_task", "请先在人机界面启动任务。");
                }
                if (name=="request_access" && space.PublicHttps && peer==null)
                    return Deny("task_active","跨站浏览仅限原授权连接。请结束原任务再申请。");
                if (name=="request_access" && space.Kind==SpaceKind.Window && (space.Available & Rights.Interact)!=0 && args.Count==0)
                    return Deny("proposal_required","操作已有窗口必须明确提交权限和时长。");
                if (name == "request_access" && space.PythonProject && args.Count == 0)
                    return Deny("proposal_required", "VS Code Python 练习需要明确申请 application、权限、时长和独立账户。");
                if (name == "request_access" && space.Lab != null && args.Count == 0)
                    return Deny("proposal_required", "实验室必须明确申请 lab、权限、时长和 require_agent=true。");
                if (name == "request_access" && args.Count != 0)
                {
                    var request = new Proposal(args);
                    if (peer == client && !request.Matches(client.Request))
                        return Wire.Failure("request_conflict", "已有申请或授权，不能替换。请先结束原连接。");
                    if (peer == null)
                    {
                        if (request.AppName!=null || request.StartUrl!=null)
                    {
                        client.Released=true;
                        return Wire.Failure("task_active","已有任务，不能把指定目标的启动申请重定向到运行中的任务。");
                    }
                    if (!request.AllowsIdentity(space.IsAgent))
                        {
                            client.Released = true;
                            return Wire.Failure("identity_mismatch", "本次申请与任务的执行身份不符。请停止操作，不得自动改用其他账户。");
                        }
                        if (request.Mode != space.Mode || (request.Requested & ~space.Available) != 0)
                        {
                            client.Released = true;
                            return Wire.Failure("scope_mismatch", "请与本人核对本地任务类型和可用操作，不能自动改换范围。");
                        }
                        client.Request = request;
                    }
                }
                if (name == "request_access" && peer == null)
                {
                    peer = client;
                    client.Until = Math.Min(until, time + 120000);
                    version++;
                    Record(client.Request == null ? "收到本机连接请求，等待本人授权" :
                        "收到申请 · " + Describe(client.Request.Requested) + " · " + client.Request.Minutes + " 分钟 · 待确认");
                }
                if (peer != client || time >= client.Until)
                {
                    client.Released = true;
                    return Wire.Failure("not_connected", "请重新申请连接。");
                }
                client.Generation = epoch;
                if (name == "request_access" || name == "get_workspace_status") return Status(client);
                if (name == "list_workspaces")
                    return Wire.Success(new { workspaces = client.Approved ? new[] { new { workspace_id = space.Id,
                        mode = space.Mode, executionMode = space.ExecutionMode, executionIdentity = space.ExecutionIdentity } } : new object[0] });
                // An amendment suspends operations, never the ability to give up
                // this connection. Preserve the initial no-ID approval boundary.
                if (!client.Approved && client.Previous != null && name=="revoke_permission" &&
                    Equals(Wire.Field(args,"permission"),"all"))
                {
                    if (!Equals(args["workspace_id"],space.Id)) return Deny("expired_id","任务标识失效。");
                    Release("助手已放弃原权限及待审变更");
                    return Wire.Success(new { revoked="all" });
                }
                if (!client.Approved) return Deny("awaiting_approval", "请等待本机用户确认。");
                if (!Equals(args["workspace_id"], space.Id)) return Deny("expired_id", "任务标识失效。");
                if (name == "list_authorized_resources")
                {
                    if (paused) return Deny("paused", "用户已接管，请等待恢复。");
                    Record("助手 · 核对授权范围");
                    Rights rights = client.Rights;
                    bool canRead = (rights & Rights.Read) != 0;
                    return Wire.Success(new {
                        state = "connected", workspace_id = space.Id, mode = space.Mode, permissions = Names(rights),
                        executionMode = space.ExecutionMode, executionIdentity = space.ExecutionIdentity, engine = space.Engine,
                        expiresIn = Seconds(client.Until), oneFrame = client.OneFrame, busy,
                        resources = new {
                            network_scope = space.NetworkScope,
                            view = (rights & Rights.View) == 0 ? null : space.Kind == SpaceKind.Window ? "one_selected_window" : "current_workspace",
                            text = !canRead ? null : space.Kind==SpaceKind.Window ? "shared_window_controls_only" : space.Lab != null ? "material_text_and_own_run" : space.IsLive ? "current_text_and_controls" : space.Kind == SpaceKind.Files ? "task_snapshots" : space.Kind == SpaceKind.Note ? "task_note" : "current_article",
                            inputCount = canRead && space.Kind == SpaceKind.Files ? (int?)space.Inputs.Length : null,
                            write = (rights & Rights.Write) == 0 ? null : space.Lab != null ? "staged_reports_only" : space.Kind == SpaceKind.Files ? "staged_text_only" : "replace_note",
                            execution = (rights & Rights.Execute) == 0 ? null : space.PythonProject ?
                                "saved_main_py_input_txt_manual_review" : "manual_approval_per_submission",
                            navigation = (rights & Rights.Navigate) == 0 ? null : space.IsLive ? "approved_start_pages_and_scroll" : "approved_articles_only",
                            interaction = (rights & Rights.Interact) != 0 ? "listed_controls_only" : null,
                            windows = canRead && space.Kind == SpaceKind.Application ? "task_app_windows_only" : null,
                            pointer = (rights & Rights.Pointer) != 0 ? "one_use_frame_same_client" : null,
                            press = (rights & Rights.Press)!=0 ? "qt_toggle_by_id_no_image" : null,
                            menu = (rights & Rights.Menu) != 0 ? "enabled_menu_entries_only" : null,
                            keyboard = (rights & Rights.Keyboard) != 0 ? "listed_keys_one_use_target" : null,
                            overview = canRead && !client.OneFrame && (rights & Rights.View)!=0 && space.Kind==SpaceKind.Application && !space.CodeEditor,
                            canExport = false, canControlHost = false, sharedWindowControl = space.Kind==SpaceKind.Window && (rights & Rights.Interact)!=0
                        }
                    });
                }
                if (name == "revoke_permission")
                {
                    string permission = (string)args["permission"];
                    if (permission == "all") Release("助手主动断开");
                    else
                    {
                        client.Rights &= ~(Rights)Enum.Parse(typeof(Rights), permission, true);
                        if (permission == "read" && (client.Rights & Rights.Execute) != 0)
                        {
                            client.Rights &= ~Rights.Execute;
                            Record("读取权限已收回，同时收回程序提交权限");
                        }
                        if (permission == "read" && (client.Rights & Rights.Interact) != 0)
                        {
                            client.Rights &= ~Rights.Interact;
                            Record("读取权限已收回，同时收回控件操作权限");
                        }
                        if ((permission=="read" || permission=="interact") && (client.Rights & Rights.Press)!=0)
                        {
                            client.Rights &= ~Rights.Press;
                            Record("依赖权限已收回，同时收回无图按下权限");
                        }
                        if ((permission=="read" || permission=="interact") && (client.Rights & Rights.Menu)!=0)
                        {
                            client.Rights &= ~Rights.Menu;
                            Record("依赖权限已收回，同时收回菜单权限");
                        }
                        if ((permission=="read" || permission=="interact") && (client.Rights & Rights.Keyboard)!=0)
                        {
                            client.Rights &= ~Rights.Keyboard;
                            Record("依赖权限已收回，同时收回按键权限");
                        }
                        if (permission == "view") client.OneFrame = false;
                        if ((client.Rights & Rights.Pointer) != 0 &&
                            (permission == "view" || permission == "read" || permission == "interact"))
                        {
                            client.Rights &= ~Rights.Pointer;
                            Record("依赖权限已收回，同时收回画面操作权限");
                        }
                        AccessChanged();
                        client.Generation = epoch;
                        version++;
                        Record("助手已放弃" + Permission(permission) + "权限");
                    }
                    return Wire.Success(new { revoked = permission });
                }
                if (name == "pause_workspace") { Pause(true); client.Generation = epoch; return Status(client); }
                if (paused) return Deny("paused", "用户已接管，请等待恢复。");
                Rights required = space.Required(name);
                if (required == Rights.None || (client.Rights & required) == 0)
                    return Deny("not_granted", "本次任务没有授予这项权限。确需新增权限时，请用 request_access 带原 workspace_id、完整所需权限和理由，等本人再次批准。");
                if (!space.Valid) return Deny("target_expired", "原目标已失效，请让用户重新选择。");
                if (name == "list_windows")
                {
                    Record("助手 · 获取已授权窗口标识");
                    return Wire.Success(new { windows = new[] { new { window_id = client.WindowId, alias = "已授权窗口" } } });
                }
                if (name == "capture_window" && !Equals(client.WindowId, args["window_id"]))
                    return Deny("expired_id", "窗口标识与本次授权不符。");
                // Scheduled previews share a task with the assistant. Yield for
                // one short frame only. Never queue behind a human operation,
                // retry an action or consume a one-shot grant before admission.
                if (previewing && name != "stop_workspace")
                {
                    int before = epoch;
                    previewWaiters++;
                    try { Monitor.Wait(gate, 600); }
                    finally { previewWaiters--; }
                    time = now();
                    if (disposed || before != epoch || peer != client || client.Released || space == null ||
                        paused || time >= until || time >= client.Until || !space.Valid)
                        return Deny("expired", "等待预览时权限或目标发生变化，未执行请求。");
                }
                if (name == "get_run_result") return space.Programs.Query((string)args["run_id"]);
                if (busy && name != "stop_workspace") return Wire.Failure("busy", "上次操作尚未结束。");
                if (space.PythonProject && space.Programs.Pending != null &&
                    (required == Rights.Interact || required == Rights.Execute))
                    return Wire.Failure("review_pending", "请等待本人审阅已保存的程序和输入。");
                if (name == "submit_program")
                {
                    if (!CurrentGrant() || cleanupFailed) return Deny("not_granted", "需要有效的提交和读取权限。");
                    if (!space.PythonProject)
                    {
                        var response = space.Lab.Submit(args);
                        if (!(response is ToolFailure))
                        {
                            Record("助手提交了一份程序，等待本人审核");
                            version++;
                        }
                        return response;
                    }
                    if (!Equals(Wire.Field(args,"saved"),true) || !Equals(Wire.Field(args,"language"),"python") || args.Count != 3)
                        return Deny("saved_required", "只允许提交已保存的 main.py 和 input.txt。请传 language=python 和 saved=true。");
                    if (client.ControlEpoch != epoch)
                        return Deny("inspect_required","请在本次授权下重新读取并核对已保存文档。");
                    client.ControlEpoch = -1;
                }
                if (name=="capture_app_overview" && (client.OneFrame || (client.Rights & Rights.Read)==0))
                    return Deny("not_granted","窗口总览需要同时允许读取窗口和多次取图。");
                if (required == Rights.Menu)
                {
                    const Rights both=Rights.Read|Rights.Interact;
                    if ((client.Rights & both)!=both) return Deny("not_granted","菜单命令需要读取和操作控件。");
                    if (name=="invoke_app_command" && client.MenuEpoch!=epoch)
                        return Deny("commands_required","请在本次授权下重新列出菜单命令。");
                    client.MenuEpoch=-1;
                }
                if (required == Rights.Keyboard)
                {
                    const Rights both = Rights.Read | Rights.Interact;
                    if ((client.Rights & both)!=both) return Deny("not_granted","后台按键需要读取和操作控件。");
                    if (name=="app_key" && client.KeyEpoch!=epoch)
                        return Deny("keys_required","请在本次授权下重新列出按键目标。");
                    client.KeyEpoch=-1;
                }
                if (required == Rights.Interact || required == Rights.Press)
                {
                    if (required==Rights.Press && ((client.Rights & Rights.Interact)==0 || !space.IsAgent))
                        return Deny("not_granted","无图按下需要独立账户和操作控件权限。");
                    if ((client.Rights & Rights.Read) == 0 || client.ControlEpoch != epoch)
                        return Deny("inspect_required", "请先在本次授权下读取控件清单。");
                    client.ControlEpoch = -1;
                }
                if (name == "inspect_controls" || name == "read_page" || required == Rights.Navigate)
                    client.ControlEpoch = -1;
                if (name == "select_app_window" && client.WindowEpoch != epoch)
                    return Deny("list_required", "请在本次授权下重新获取应用窗口清单。");
                if (required == Rights.Pointer)
                {
                    const Rights needed = Rights.View | Rights.Read | Rights.Interact;
                    if (client.OneFrame || (client.Rights & needed) != needed || !Equals(client.FrameTicket,args["frame_id"]))
                        return Deny("frame_required", "请在当前授权下重新获取画面并确认目标。");
                }
                if (name=="inspect_controls" || name=="list_key_targets")
                    client.MenuEpoch = client.KeyEpoch = client.ControlEpoch = -1;
                if (required == Rights.Interact || required == Rights.Press || required == Rights.Pointer || name == "select_app_window" || name=="app_key" || name=="invoke_app_command")
                {
                    client.MenuEpoch = client.KeyEpoch = client.WindowEpoch = client.ControlEpoch = -1;
                    client.FrameTicket = null;
                }
                if (name == "list_app_windows" || name=="capture_app_overview") client.WindowEpoch = -1;
                if (required == Rights.View)
                {
                    if (time < client.LastCapture) return Wire.Failure("rate_limit", "请间隔一秒再取图。");
                    client.LastCapture = time + 1000;
                    prepareFrame = name == "capture_workspace" && (client.Rights & Rights.Pointer) != 0;
                    client.FrameTicket = null;
                }
                target = space;
                generation = epoch;
                if (name == "open_page") operation = navigation = new CancellationTokenSource();
                if (name == "create_report") operation = remoteReport = new CancellationTokenSource();
                busy = true;
            }
            try
            {
                if (name == "stop_workspace")
                {
                    Stop("助手按授权结束任务", target);
                    return Wire.Success(new { stopped = true, cleanupConfirmed = !State().CleanupFailed });
                }
                LabReport report = null;
                Frame receivedFrame = null;
                object result;
                LabProgram saved = null;
                Func<bool> confirm = delegate
                {
                    // Re-check at the worker boundary, after slow target resolution.
#if LIGHTSPACE_CHECKS
                    if (name=="invoke_control" && TestBoundary!=null) TestBoundary("permit_invoke_control");
#endif
                    lock (gate)
                    {
                        long time=now();
                        return !disposed && !paused && !stopping && target==space && peer==client &&
                            generation==epoch && client.Approved && !client.Released && time<until &&
                            time<client.Until && (client.Rights & target.Required(name))!=0 && target.Valid &&
                            (name!="submit_program" || CurrentGrant());
                    }
                };
                if (name=="submit_program")
                {
                    saved = target.SavedProject(confirm);
                    result = null;
                }
                else if (name=="capture_workspace" || name=="capture_window")
                {
                    receivedFrame=target.ReadFrame(prepareFrame,Equals(Wire.Field(args,"canvas_only"),true),delegate {
#if LIGHTSPACE_CHECKS
                        if (TestBoundary!=null) TestBoundary("read_pixels");
#endif
                        return confirm();
                    });
                    result=receivedFrame.ForClient();
                }
                else if (name == "create_report")
                {
                    report = target.Lab.Prepare((string)args["format"], (string)args["title"], (string)args["text"], true, operation.Token);
                    result = Wire.Success(new { state = "staged", format = report.Format, bytes = report.Bytes.Length, saved = false });
                }
                else result = target.Perform(name, args, operation == null ? CancellationToken.None : operation.Token, confirm);
#if LIGHTSPACE_CHECKS
                if (TestBoundary!=null) TestBoundary("commit_"+name);
#endif
                lock (gate)
                {
                    if (!confirm())
                    {
                        if (name=="app_pointer" || name=="app_key" || name=="invoke_app_command" ||
                            name=="invoke_control" || name=="set_control_text" || name=="press_app_control" ||
                            name=="open_page" || name=="scroll_page" || name=="select_app_window" ||
                            name=="update_note" || name=="write_output")
                            return Deny("partial",LiveFailure.Explain("partial"));
                        return Wire.Failure("expired", "操作期间权限或目标发生变化，已丢弃返回内容。");
                    }
                    if (saved != null)
                    {
                        var response = target.Programs.Submit(saved);
                        if (!(response is ToolFailure))
                        {
                            target.Programs.Latest = null;
                            Record("助手提交了已保存的 main.py 和 input.txt，等待本人审核");
                            version++;
                        }
                        return response;
                    }
                    if (report != null) target.Lab.Add(report);
                    if (client.OneFrame && (name == "capture_workspace" || name == "capture_window"))
                    {
                        client.Rights &= ~Rights.View;
                        client.OneFrame = false;
                    }
                    if (name == "inspect_controls" && ((client.Rights & Rights.Interact) != 0 ||
                        target.PythonProject && CurrentGrant()))
                        client.ControlEpoch = epoch;
                    if (name == "list_app_windows" || name=="capture_app_overview") client.WindowEpoch = epoch;
                    if (name == "list_key_targets") client.KeyEpoch=epoch;
                    if (name == "list_app_commands") client.MenuEpoch=epoch;
                    if (receivedFrame!=null)
                    {
                        target.PublishFrame(receivedFrame);
                        client.FrameTicket=receivedFrame.Ticket;
                    }
                    Record("助手 · " + Activity(name));
                    return result;
                }
            }
            catch (FrameException failure) { return Deny(failure.Code.ToString(), failure.Message); }
            catch (LiveFailure failure) { return Deny(failure.Code ?? "operation_failed", failure.Message); }
            catch (Exception error)
            {
                string message = error is InvalidOperationException && !error.Message.Contains("\\") && error.Message.Length <= 140
                    ? error.Message : "操作失败，请在轻境检查任务范围、输入及状态。";
                return Deny("operation_failed", message);
            }
            finally
            {
                if (operation != null)
                {
                    lock (gate)
                    {
                        if (navigation == operation) navigation = null;
                        if (remoteReport == operation) remoteReport = null;
                    }
                    operation.Dispose();
                }
                Finish(target);
            }
        }

        private object Deny(string code, string reason)
        {
            Record("未执行或未交付 · " + code);
            return Wire.Failure(code, reason);
        }

        private static string Activity(string name)
        {
            switch (name)
            {
                case "capture_workspace": case "capture_window": return "读取一帧画面";
                case "read_note": return "读取便笺";
                case "update_note": return "更新便笺";
                case "list_files": return "查看文件清单";
                case "read_lab_input": return "读取实验材料正文";
                case "create_report": return "生成待审阅报告";
                case "read_file": return "读取文本";
                case "write_output": return "创建待审阅文件";
                case "list_pages": return "查看资料清单";
                case "open_page": return "切换资料";
                case "read_page": return "读取正文";
                case "scroll_page": return "改变阅读进度";
                case "inspect_controls": return "读取文字和控件清单";
                case "list_app_windows": return "读取本次应用窗口清单";
                case "select_app_window": return "切换本次应用的观察窗口";
                case "app_pointer": return "已投递一次画面操作，效果待核对";
                case "capture_app_overview": return "查看任务内多窗口画面";
                case "list_app_commands": return "列出当前窗口的菜单命令";
                case "invoke_app_command": return "菜单命令已入队，效果待核对";
                case "list_key_targets": return "列出按键目标";
                case "app_key": return "向指定目标发送了一次按键或编辑操作";
                case "press_app_control": return "按控件标识按下 Qt 复选框（无图），效果待核对";
                case "invoke_control": return "调用已列出的按钮或链接";
                case "set_control_text": return "向已列出的控件填写文字";
                default: return name;
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                disposed = true;
                if (peer != null) Release("退出管理器，撤销连接");
            }
            monitor.Dispose();
            Stop("退出管理器");
            settled.Wait(15000);
        }
    }
}
