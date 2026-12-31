using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace LightSpace
{
    internal sealed class WindowLease : IDisposable
    {
        private const uint ObjectCreate = 0x8000, ObjectDestroy = 0x8001, ObjectHide = 0x8003,
                           ObjectNameChange = 0x800C, Quit = 0x0012, Barrier = 0x8001;
        private readonly object gate = new object();
        private readonly WindowTarget target;
        private readonly Thread watcher;
        private volatile FrameError ended;
        private volatile bool cleanupFailed;
        private bool busy;
        private uint watcherId;
        private int requested, acknowledged;
        private int treeVersion;
        private string source = "", quality = "";

        internal string Source { get { lock (gate) return source; } }
        internal string Quality { get { lock (gate) return quality; } }
        internal bool IsValid
        {
            get
            {
                if (ended != FrameError.None || !watcher.IsAlive) return false;
                if (target.HasSameOwner()) return true;
                End(FrameError.InvalidTarget);
                return false;
            }
        }

        internal static WindowTarget[] Candidates() { return WindowTarget.List(0); }

        private WindowLease(WindowTarget target)
        {
            this.target = target;
            watcher = new Thread(Watch) { IsBackground = true, Name = "LightSpace window lifetime" };
        }

        internal static WindowLease Open(WindowTarget target)
        {
            if (target == null) throw new FrameException(FrameError.InvalidTarget);
            target.CheckFreshSelection();
            target.Validate();
            var lease = new WindowLease(target);
            try
            {
                lock (lease.gate)
                {
                    lease.watcher.Start();
                    if (!Monitor.Wait(lease.gate, 2000)) throw new FrameException(FrameError.MonitorFailed);
                    lease.CheckAlive();
                }
                target.Validate();
                return lease;
            }
            catch { lease.Dispose(); throw; }
        }

        private void CheckAlive()
        {
            if (ended != FrameError.None) throw new FrameException(ended);
        }

        // Only this PID and GUI thread. WINEVENT_OUTOFCONTEXT never loads code
        // in the target. A destroyed window invalidates the lease even if a
        // subsequent window has the same handle, caption, thread and class.
        private void OnChange(IntPtr hook, uint kind, IntPtr hwnd, int obj, int child, uint tid, uint time)
        {
            // Bound to this PID and thread. A child HWND might be reused
            // between observation and delivery, even with identical labels.
            if (obj == 0 && child == 0 && (kind == ObjectDestroy || kind == ObjectCreate || kind == ObjectHide))
                Interlocked.Increment(ref treeVersion);
            if (hwnd != target.Handle || obj != 0 || child != 0) return;
            if (kind == ObjectDestroy || kind == ObjectCreate) End(FrameError.InvalidTarget);
            if (kind == ObjectHide) End(FrameError.Hidden);
            if (kind == ObjectNameChange) End(FrameError.TitleChanged);
        }

        private void Watch()
        {
            WinEvent callback = OnChange;
            IntPtr hook = IntPtr.Zero;
            try
            {
                Message msg;
                PeekMessage(out msg, IntPtr.Zero, 0, 0, 0); // Ensure PostThreadMessage has a queue.
                hook = SetWinEventHook(ObjectCreate, ObjectNameChange, IntPtr.Zero, callback,
                    target.Pid, target.ThreadId, 2 /* WINEVENT_SKIPOWNPROCESS | WINEVENT_OUTOFCONTEXT */);
                if (hook == IntPtr.Zero) return;
                lock (gate)
                {
                    watcherId = GetCurrentThreadId();
                    Monitor.PulseAll(gate);
                }
                while (ended == FrameError.None && GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
                {
                    if (msg.Window != IntPtr.Zero || msg.Id != Barrier) continue;
                    lock (gate)
                    {
                        acknowledged = msg.Argument.ToInt32();
                        Monitor.PulseAll(gate);
                    }
                }
            }
            catch { End(FrameError.MonitorFailed); }
            finally
            {
                if (hook != IntPtr.Zero) UnhookWinEvent(hook);
                GC.KeepAlive(callback);
                lock (gate)
                {
                    watcherId = 0;
                    if (ended == FrameError.None) ended = FrameError.MonitorFailed;
                    Monitor.PulseAll(gate);
                }
            }
        }

        private void End(FrameError reason)
        {
            lock (gate)
            {
                if (ended != FrameError.None) return;
                ended = reason;
                if (watcherId != 0) PostThreadMessage(watcherId, Quit, IntPtr.Zero, IntPtr.Zero);
                Monitor.PulseAll(gate);
            }
        }

        // If the event pump stopped or hasn't caught up, withhold the frame.
        private void CheckEvents()
        {
            lock (gate)
            {
                CheckAlive();
                int sequence = ++requested;
                if (!PostThreadMessage(watcherId, Barrier, new IntPtr(sequence), IntPtr.Zero))
                    throw new FrameException(FrameError.MonitorFailed);
                while (acknowledged != sequence)
                {
                    CheckAlive();
                    if (!Monitor.Wait(gate, 1000)) throw new FrameException(FrameError.MonitorFailed);
                }
                CheckAlive();
            }
        }

        internal int ControlCheckpoint()
        {
            CheckEvents();
            return Volatile.Read(ref treeVersion);
        }

        internal Bitmap Capture(Action authorize=null)
        {
            lock (gate)
            {
                CheckAlive();
                if (busy) throw new FrameException(FrameError.Busy);
                busy = true;
            }
            try
            {
                CheckEvents();
                Size size = target.Validate();
                using (var frame = new WindowFrame(target, size))
                {
                    CheckAlive();
                    FrameProcess.Render(frame, target.Desktop, this,delegate {
                        CheckEvents();
                        if (target.Validate()!=size) throw new FrameException(FrameError.Resized);
                        if (authorize!=null) authorize();
                        CheckAlive();
                    });
                    string method, status;
                    var bitmap = frame.ReadImage(out method, out status);
                    try
                    {
                        if (target.Validate() != size) throw new FrameException(FrameError.Resized);
                        CheckEvents();
                        lock (gate)
                        {
                            CheckAlive();
                            source = method;
                            quality = status;
                            return bitmap;
                        }
                    }
                    catch { bitmap.Dispose(); throw; }
                }
            }
            catch (FrameException error)
            {
                switch (error.Code)
                {
                    case FrameError.InvalidTarget:
                    case FrameError.TitleChanged:
                    case FrameError.Hidden:
                    case FrameError.WrongDesktop:
                    case FrameError.Protected:
                    case FrameError.MonitorFailed:
                    case FrameError.Unavailable:
                    case FrameError.CleanupFailed:
                        End(error.Code);
                        break;
                }
                CheckAlive();
                throw;
            }
            catch (Exception)
            {
                CheckAlive();
                throw new FrameException(FrameError.Failed);
            }
            finally
            {
                lock (gate) { busy = false; Monitor.PulseAll(gate); }
            }
        }

        public void Dispose()
        {
            End(FrameError.Cancelled);
            bool stopped = !watcher.IsAlive || watcher.Join(1000);
            var timer = Stopwatch.StartNew();
            lock (gate)
            {
                // Render observes cancellation within its next 20 ms wait slice.
                while (busy && timer.ElapsedMilliseconds < 1500) Monitor.Wait(gate, 50);
                if (busy || !stopped || cleanupFailed) throw new FrameException(FrameError.CleanupFailed);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Message
        {
            internal IntPtr Window;
            internal uint Id;
            internal IntPtr Argument, Parameter;
            internal uint Time;
            internal int X, Y;
            internal uint Private;
        }
        private delegate void WinEvent(IntPtr hook, uint kind, IntPtr hwnd, int obj, int child, uint tid, uint time);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint from, uint to, IntPtr module, WinEvent callback, int process, uint tid, uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr handle);
        [DllImport("user32.dll")] private static extern bool PeekMessage(out Message msg, IntPtr hwnd, uint min, uint max, uint flags);
        [DllImport("user32.dll")] private static extern int GetMessage(out Message msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint tid, uint msg, IntPtr wp, IntPtr lp);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

        private static class FrameProcess
        {
            private static void Require(bool ok)
            {
                if (!ok) throw new FrameException(FrameError.Failed);
            }

            internal static void Render(WindowFrame frame, string desktop, WindowLease lease, Action authorize)
            {
                IntPtr job = CreateJobObject(IntPtr.Zero, null);
                Require(job != IntPtr.Zero);
                ProcessInfo child = new ProcessInfo();
                try
                {
                    var limits = new ExtendedLimits();
                    limits.Basic.Flags = 0x2008 /* KILL_ON_JOB_CLOSE | ACTIVE_PROCESS */;
                    limits.Basic.Limit = 1;
                    Require(SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(limits)));
                    lease.CheckAlive();
                    child = Start(frame, desktop, job);
                    var clock = Stopwatch.StartNew();
                    for (;;)
                    {
                        lease.CheckAlive();
                        frame.PermitRender(authorize);
                        uint wait = WaitForSingleObject(child.Process, 10);
                        if (wait == 0) break;
                        Require(wait == 258 /* WAIT_TIMEOUT */);
                        if (clock.ElapsedMilliseconds >= 5000) throw new FrameException(FrameError.Timeout);
                    }
                    int result;
                    Require(GetExitCodeProcess(child.Process, out result));
                    Require(Enum.IsDefined(typeof(FrameError), result));
                    if (result != 0) throw new FrameException((FrameError)result);
                }
                finally
                {
                    CloseHandle(job);
                    if (child.Process != IntPtr.Zero)
                    {
                        uint wait = WaitForSingleObject(child.Process, 1000);
                        CloseHandle(child.Process);
                        CloseHandle(child.Thread);
                        if (wait != 0)
                        {
                            lease.cleanupFailed = true;
                            throw new FrameException(FrameError.CleanupFailed);
                        }
                    }
                }
            }

            private static ProcessInfo Start(WindowFrame frame, string desktop, IntPtr job)
            {
                string folder = AppDomain.CurrentDomain.BaseDirectory;
                string exe = Path.Combine(folder, "LightSpace.Capture.exe");
                var command = new StringBuilder(String.Format(CultureInfo.InvariantCulture,
                    "\"{0}\" --frame-v2 {1} {2}", exe, frame.Handle.ToInt64(), frame.Capacity));
                var info = new StartupEx();
                info.Startup.Size = Marshal.SizeOf(info);
                info.Startup.Desktop = @"WinSta0\" + desktop;
                IntPtr length = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref length);
                Require(length != IntPtr.Zero);
                IntPtr list = Marshal.AllocHGlobal(length);
                IntPtr handles = Marshal.AllocHGlobal(2 * IntPtr.Size);
                try
                {
                    Require(InitializeProcThreadAttributeList(list, 2, 0, ref length));
                    info.Attributes = list;
                    Marshal.WriteIntPtr(handles, frame.Handle);
                    Marshal.WriteIntPtr(handles, IntPtr.Size, job);
                    // Inherit only the anonymous section. Join the job atomically at process creation.
                    Require(UpdateProcThreadAttribute(list, 0, new IntPtr(0x2000D), IntPtr.Add(handles, IntPtr.Size),
                        new IntPtr(IntPtr.Size), IntPtr.Zero, IntPtr.Zero));
                    string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                    IntPtr environment = Marshal.StringToHGlobalUni("PATH=" + Environment.SystemDirectory +
                        "\0SystemRoot=" + windows + "\0windir=" + windows + "\0");
                    try
                    {
                        Require(SetHandleInformation(frame.Handle, 1, 1));
                        Require(UpdateProcThreadAttribute(list, 0, new IntPtr(0x20002), handles,
                            new IntPtr(IntPtr.Size), IntPtr.Zero, IntPtr.Zero));
                        ProcessInfo child;
                        Require(CreateProcess(exe, command, IntPtr.Zero, IntPtr.Zero, true,
                            0x08080400 /* NO_WINDOW | EXTENDED_STARTUPINFO | UNICODE_ENVIRONMENT */,
                            environment, folder, ref info, out child));
                        return child;
                    }
                    finally
                    {
                        SetHandleInformation(frame.Handle, 1, 0);
                        Marshal.FreeHGlobal(environment);
                    }
                }
                finally
                {
                    if (info.Attributes != IntPtr.Zero) DeleteProcThreadAttributeList(list);
                    Marshal.FreeHGlobal(handles);
                    Marshal.FreeHGlobal(list);
                    GC.KeepAlive(frame);
                }
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct BasicLimits
            {
                internal long ProcessTime, JobTime;
                internal uint Flags;
                internal UIntPtr Minimum, Maximum;
                internal uint Limit;
                internal UIntPtr Affinity;
                internal uint Priority, Scheduling;
            }
            [StructLayout(LayoutKind.Sequential)]
            private struct ExtendedLimits
            {
                internal BasicLimits Basic;
                internal ulong Reads, Writes, Other, BytesRead, BytesWritten, BytesOther;
                internal UIntPtr ProcessSize, JobSize, ProcessPeak, JobPeak;
            }
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            private struct StartupInfo
            {
                internal int Size;
                internal string Reserved, Desktop, Title;
                internal uint X, Y, Width, Height, Columns, Rows, Fill, Flags;
                internal short Show, Extra;
                internal IntPtr ExtraData, Input, Output, Error;
            }
            [StructLayout(LayoutKind.Sequential)]
            private struct StartupEx { internal StartupInfo Startup; internal IntPtr Attributes; }
            [StructLayout(LayoutKind.Sequential)]
            private struct ProcessInfo { internal IntPtr Process, Thread; internal uint Pid, Tid; }
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObject(IntPtr attributes, string name);
            [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(IntPtr job, int kind, ref ExtendedLimits limits, int size);
            [DllImport("kernel32.dll")] private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
            [DllImport("kernel32.dll")] private static extern bool UpdateProcThreadAttribute(IntPtr list, int flags, IntPtr key, IntPtr value, IntPtr size, IntPtr previous, IntPtr returned);
            [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr list);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool CreateProcess(string file, StringBuilder command, IntPtr processInfo, IntPtr threadInfo, bool inherit, uint flags, IntPtr env, string directory, ref StartupEx info, out ProcessInfo child);
            [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
            [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr process, out int result);
            [DllImport("kernel32.dll")] private static extern bool SetHandleInformation(IntPtr handle, int mask, int flags);
            [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        }
    }
}
