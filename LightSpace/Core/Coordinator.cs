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
        internal readonly string Purpose, Mode;
        internal readonly int Minutes;
        internal readonly Rights Requested;
        internal readonly bool Single, RequireAgent;

        internal Proposal(Map args)
        {
            Purpose = ((string)args["purpose"]).Trim();
            Mode = (string)args["mode"];
            Minutes = (int)args["duration_minutes"];
            foreach (string name in (object[])args["permissions"])
                Requested |= (Rights)Enum.Parse(typeof(Rights), name, true);
            Single = (Requested & Rights.View) != 0 && !Equals(Wire.Field(args, "one_frame"), false);
            RequireAgent = Equals(Wire.Field(args, "require_agent"), true);
        }

        internal bool Matches(Proposal other)
        {
            return other != null && Mode == other.Mode && Purpose == other.Purpose && Minutes == other.Minutes &&
                Requested == other.Requested && Single == other.Single && RequireAgent == other.RequireAgent;
        }
    }

    internal sealed class Connection
    {
        internal Proposal Request;
        internal readonly string Code = Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant();
        internal string WindowId = Guid.NewGuid().ToString("N");
        internal Rights Rights;
        internal bool OneFrame;
        internal long Until, LastCapture;
        internal bool Approved;
        internal int Generation;
        internal int ControlEpoch = -1;
        internal volatile bool Released;
    }

    internal sealed class Snapshot
    {
        internal Proposal Request;
        internal Workspace Space;
        internal bool Paused, Busy, Starting, Stopping, Approved, OneFrame, CleanupFailed;
        internal int Seconds, PairSeconds;
        internal string Code, LastStop;
        internal Rights Rights;
        internal int Version, LogVersion;
    }

    internal sealed class Coordinator : IDisposable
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
        private readonly ManualResetEventSlim settled = new ManualResetEventSlim(true);
        private readonly Func<long> now;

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
                    Request = peer == null ? null : peer.Request,
                    Space = space, Paused = paused, Busy = busy, Starting = starting, Stopping = stopping,
                    Approved = peer != null && peer.Approved, Code = peer == null ? null : peer.Code, LastStop = lastStop,
                    OneFrame = peer != null && peer.OneFrame, CleanupFailed = cleanupFailed,
                    Rights = peer == null ? Rights.None : peer.Rights, Version = version, LogVersion = logVersion,
                    Seconds = Seconds(until), PairSeconds = peer == null ? 0 : Seconds(peer.Until)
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

        internal void Start(Options options)
        {
            if (options.Minutes < 1 || options.Minutes > 60) throw new ArgumentException("时长应为 1 到 60 分钟。");
            CancellationTokenSource startup;
            lock (gate)
            {
                if (disposed || starting || stopping || space != null || cleanupFailed)
                    throw new InvalidOperationException("上一个任务尚未结束。");
                startup = initializing = new CancellationTokenSource(30000);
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
                    until = now() + options.Minutes * 60000L;
                    space = created;
                    created = null;
                    paused = false;
                    busy = previewing = false;
                    AccessChanged();
                    starting = false;
                    initializing = null;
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
                    Release(peer.Approved ? "授权到期，已断开助手，本地任务继续" : "连接请求已过期");
            }
            if (expired != null) Stop("任务到期，自动结束", expired);
            if (invalid != null) Stop(invalid.Kind == SpaceKind.Window ?
                "原窗口已关闭、隐藏或改名，已停止共享，请重新选择。" :
                "任务进程已退出，已撤销授权。", invalid);
        }

        private void Cleanup(Workspace old)
        {
            try { old.Dispose(); }
            catch
            {
                lock (gate) cleanupFailed = true;
                Record("清理未确认，请退出轻境后检查任务进程");
            }
        }

        internal void Stop(string reason, Workspace expected = null)
        {
            Workspace old;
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
                space = null;
                until = 0;
                paused = busy = previewing = false;
                version++;
                AccessChanged();
            }
            Cleanup(old);
            lock (gate)
            {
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

        private void Release(string message)
        {
            if (peer == null) return;
            CancelNavigation();
            peer.Released = true;
            peer.Rights = Rights.None;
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
                return !disposed && client == peer && !client.Released && space != null &&
                    client.Generation == epoch && now() < client.Until && space.Valid;
        }

        internal void Revoke(string code)
        {
            lock (gate)
                if (peer != null && peer.Code == code) Release(peer.Approved ? "已撤销本次授权" : "已拒绝连接");
        }

        internal void Authorize(string code, Rights rights, bool oneFrame, int? minutes = null)
        {
            lock (gate)
            {
                long time = now();
                if (space == null || peer == null || peer.Code != code || time >= until || time >= peer.Until)
                    throw new InvalidOperationException("请求已过期，请让助手重新连接。");
                if (rights == Rights.None || (rights & ~space.Available) != 0 || (rights & ~Rights.Stop) == 0)
                    throw new InvalidOperationException("请先选择本次任务允许的操作。");
                if ((rights & Rights.Interact) != 0 && (rights & Rights.Read) == 0)
                    throw new InvalidOperationException("操作控件需要先读取控件。请同时勾选读取，或取消操作权限。");
                if (!space.Valid) throw new InvalidOperationException("目标已失效，请重新选择。");
                long deadline = peer.Approved ? peer.Until : until;
                var request = peer.Request;
                if (request != null)
                {
                    if ((rights & ~request.Requested) != 0 || request.Single && (rights & Rights.View) != 0 && !oneFrame)
                        throw new InvalidOperationException("不能超出申请范围，请让助手重新申请。");
                    if (minutes.HasValue && (minutes.Value < 1 || minutes.Value > request.Minutes))
                        throw new InvalidOperationException("授权时长不能超过申请时长。");
                    deadline = Math.Min(deadline, time + (minutes ?? request.Minutes) * 60000L);
                }
                CancelNavigation();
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
                if (automaticPreview && (busy || previewWaiters > 0)) return false;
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
            if (peer != client || client.Released || space == null) return Wire.Success(new { state = "disconnected" });
            if (!client.Approved)
            {
                var r = client.Request;
                if (r == null) return Wire.Success(new { state = "pending", code = client.Code, expiresIn = Seconds(client.Until) });
                return Wire.Success(new { state = "pending", code = client.Code, expiresIn = Seconds(client.Until),
                    mode = r.Mode, requestedPermissions = Names(r.Requested), durationMinutes = r.Minutes,
                    maxGrantSeconds = Math.Min(r.Minutes * 60, Seconds(until)), oneFrame = r.Single,
                    requireAgent = r.RequireAgent });
            }
            return Wire.Success(new { state = paused ? "paused" : "connected", workspace_id = space.Id, mode = space.Mode,
                executionIdentity = space.ExecutionIdentity, engine = space.Engine,
                permissions = Names(client.Rights), expiresIn = Seconds(client.Until), oneFrame = client.OneFrame, busy });
        }

        internal object Invoke(Connection client, string name, Map args)
        {
            if (!Operation.Valid(name, args)) return Wire.Failure("invalid_arguments", "操作或参数不符合约定。");
            Workspace target;
            int generation;
            CancellationTokenSource operation = null;
            lock (gate)
            {
                long time = now();
                if (client.Released || space == null || disposed || time >= until)
                {
                    client.Released = true;
                    return Wire.Failure("no_task", "请先在人机界面启动任务。");
                }
                if (name == "request_access" && args.Count != 0)
                {
                    var request = new Proposal(args);
                    if (peer == client && !request.Matches(client.Request))
                        return Wire.Failure("request_conflict", "已有申请或授权，不能替换。请先结束原连接。");
                    if (peer == null)
                    {
                        if (request.RequireAgent && !space.IsAgent)
                        {
                            client.Released = true;
                            return Wire.Failure("identity_mismatch", "本次申请要求独立账户。请由本人在轻境中选择独立账户启动任务。");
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
                        mode = space.Mode, executionIdentity = space.ExecutionIdentity } } : new object[0] });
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
                        executionIdentity = space.ExecutionIdentity, engine = space.Engine,
                        expiresIn = Seconds(client.Until), oneFrame = client.OneFrame, busy,
                        resources = new {
                            view = (rights & Rights.View) == 0 ? null : space.Kind == SpaceKind.Window ? "one_selected_window" : "current_workspace",
                            text = !canRead ? null : space.IsLive ? "current_text_and_controls" : space.Kind == SpaceKind.Files ? "task_snapshots" : space.Kind == SpaceKind.Note ? "task_note" : "current_article",
                            inputCount = canRead && space.Kind == SpaceKind.Files ? (int?)space.Inputs.Length : null,
                            write = (rights & Rights.Write) == 0 ? null : space.Kind == SpaceKind.Files ? "staged_text_only" : "replace_note",
                            navigation = (rights & Rights.Navigate) == 0 ? null : space.IsLive ? "approved_start_pages_and_scroll" : "approved_articles_only",
                            interaction = (rights & Rights.Interact) != 0 ? "listed_controls_only" : null,
                            canExport = false, canControlHost = false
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
                        if (permission == "read" && (client.Rights & Rights.Interact) != 0)
                        {
                            client.Rights &= ~Rights.Interact;
                            Record("读取权限已收回，同时收回控件操作权限");
                        }
                        if (permission == "view") client.OneFrame = false;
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
                    return Deny("not_granted", "本次任务没有授予这项权限。");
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
                if (busy && name != "stop_workspace") return Wire.Failure("busy", "上次操作尚未结束。");
                if (required == Rights.Interact)
                {
                    if ((client.Rights & Rights.Read) == 0 || client.ControlEpoch != epoch)
                        return Deny("inspect_required", "请先在本次授权下读取控件清单。");
                    client.ControlEpoch = -1;
                }
                if (name == "inspect_controls" || name == "read_page" || required == Rights.Navigate)
                    client.ControlEpoch = -1;
                if (required == Rights.View)
                {
                    if (time < client.LastCapture) return Wire.Failure("rate_limit", "请间隔一秒再取图。");
                    client.LastCapture = time + 1000;
                }
                target = space;
                generation = epoch;
                if (name == "open_page") operation = navigation = new CancellationTokenSource();
                busy = true;
            }
            try
            {
                if (name == "stop_workspace")
                {
                    Stop("助手按授权结束任务", target);
                    return Wire.Success(new { stopped = true, cleanupConfirmed = !State().CleanupFailed });
                }
                object result = target.Perform(name, args, operation == null ? CancellationToken.None : operation.Token);
                lock (gate)
                {
                    if (target != space || peer != client || generation != epoch || now() >= client.Until || !target.Valid)
                        return Wire.Failure("expired", "操作期间权限或目标发生变化，已丢弃返回内容。");
                    if (client.OneFrame && (name == "capture_workspace" || name == "capture_window"))
                    {
                        client.Rights &= ~Rights.View;
                        client.OneFrame = false;
                    }
                    if (name == "inspect_controls" && (client.Rights & Rights.Interact) != 0)
                        client.ControlEpoch = epoch;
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
                    lock (gate) if (navigation == operation) navigation = null;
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
                case "read_file": return "读取文本";
                case "write_output": return "创建待审阅文件";
                case "list_pages": return "查看资料清单";
                case "open_page": return "切换资料";
                case "read_page": return "读取正文";
                case "scroll_page": return "改变阅读进度";
                case "inspect_controls": return "读取文字和控件清单";
                case "invoke_control": return "调用已列出的按钮或链接";
                case "set_control_text": return "向已列出的控件填写文字";
                default: return name;
            }
        }

        public void Dispose()
        {
            lock (gate) disposed = true;
            monitor.Dispose();
            Stop("退出管理器");
            settled.Wait(15000);
        }
    }
}
