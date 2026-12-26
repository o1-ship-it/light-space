using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace LightSpace
{
    internal sealed class DesktopTask : IDisposable
    {
        private readonly Guid key = Guid.NewGuid();
        private readonly BlockingCollection<Action> commands = new BlockingCollection<Action>(1);
        private readonly object calls = new object();
        private readonly SafeFileHandle job = DesktopNative.NewJob();
        private readonly Thread thread;
        private readonly Endpoint note = new Endpoint();
        private readonly Endpoint frames = new Endpoint();
        private IntPtr desktop;
        private long window;
        private byte[] expected;
        private int stopping;
        private volatile int currentPage, pageCount;
        private volatile string state = "启动中";

        // No parent thread binds to the new desktop. PrintWindow may start native threads
        // that retain their desktop until process exit, so the reader is also a job member.
        private sealed class Endpoint
        {
            internal DesktopNative.Child Child;
            internal BinaryReader Reader;
            internal BinaryWriter Writer;
            private NamedPipeServerStream pipe;
            internal bool Started { get { return Child.process != IntPtr.Zero; } }
            internal bool Alive { get { return Started && DesktopNative.WaitForSingleObject(Child.process, 0) == 258; } }

            internal void Connect(SafeFileHandle job, Guid key, bool capture)
            {
                var policy = new PipeSecurity();
                policy.SetAccessRuleProtection(true, false);
                policy.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                                                        PipeAccessRights.FullControl, AccessControlType.Deny));
                using (var identity = WindowsIdentity.GetCurrent())
                    policy.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
                pipe = new NamedPipeServerStream(DesktopNative.PipeName(key, capture), PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, policy);
                Child = DesktopNative.Launch(job, key, capture);
                var connected = Task.Factory.FromAsync(pipe.BeginWaitForConnection, pipe.EndWaitForConnection, null);
                while (!connected.Wait(50))
                    if (!Alive) throw new IOException("便笺进程未能启动。");
                uint actual;
                if (!DesktopNative.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out actual) || actual != Child.pid)
                    throw new IOException("便笺进程身份校验失败。");
                Reader = new BinaryReader(pipe, DesktopNative.Utf8, true);
                Writer = new BinaryWriter(pipe, DesktopNative.Utf8, true);
            }

            internal bool Close()
            {
                try { if (pipe != null) pipe.Dispose(); }
                catch (IOException) { /* The peer may have exited during connection. */ }
                if (!Started) return true;
                bool stopped = DesktopNative.WaitForSingleObject(Child.process, 1000) == 0;
                DesktopNative.CloseHandle(Child.process);
                return stopped;
            }
        }

        private DesktopTask()
        {
            thread = new Thread(Run) { IsBackground = true, Name = "LightSpace note session" };
            thread.SetApartmentState(ApartmentState.MTA);
        }

        internal static DesktopTask Start()
        {
            var task = new DesktopTask();
            try
            {
                task.thread.Start();
                task.Call(task.Connect, 9000);
                return task;
            }
            catch { task.Dispose(); throw; }
        }

        internal string Status { get { return state; } }
        internal bool IsValid { get { return !IsStopped; } }
        internal int PageCount { get { return pageCount; } }
        internal int Page { get { return currentPage; } }
        internal uint NoteProcessId { get { return note.Child.pid; } }
        internal uint FrameProcessId { get { return frames.Child.pid; } }

        private Bitmap Connect()
        {
            // READOBJECTS | CREATEWINDOW | ENUMERATE | WRITEOBJECTS. No switch right.
            desktop = DesktopNative.CreateDesktop(DesktopNative.DesktopName(key), IntPtr.Zero, IntPtr.Zero, 0,
                                                   0x0001 | 0x0002 | 0x0040 | 0x0080, IntPtr.Zero);
            if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            DesktopNative.EnsureNonInput(desktop);
            note.Connect(job, key, false);
            window = note.Reader.ReadInt64();
            ReadAcknowledgement();
            return null;
        }

        private void ReadAcknowledgement()
        {
            int page = note.Reader.ReadInt32(), count = note.Reader.ReadInt32();
            byte[] digest = note.Reader.ReadBytes(DesktopNative.DigestLength);
            if (page < 1 || page > count || count > DesktopNative.MaxBody + 1 || digest.Length != DesktopNative.DigestLength)
                throw new InvalidDataException("便笺画面校验信息无效。");
            expected = digest;
            currentPage = page;
            pageCount = count;
            state = count > 1 ? "运行中 · 第 " + page + " / " + count + " 页" : "运行中";
        }

        internal void SetNote(string title, string body)
        {
            DesktopNative.ValidateNote(title, body);
            Call(delegate
            {
                DesktopNative.EnsureNonInput(desktop);
                note.Writer.Write(DesktopNative.Update);
                note.Writer.Write(title);
                note.Writer.Write(body);
                note.Writer.Flush();
                ReadAcknowledgement();
                return null;
            }, 4500);
        }

        internal Bitmap Capture() { return Call(delegate { return ReadFrame(false); }, 5500); }

        internal Bitmap Capture(int page)
        {
            return CapturePage(page, false);
        }

        internal Bitmap CaptureSurface(int page) { return CapturePage(page, true); }

        private Bitmap CapturePage(int page, bool surface)
        {
            return Call(delegate
            {
                if (page < (surface ? 0 : 1) || page > pageCount)
                    throw new ArgumentOutOfRangeException("page", "便笺页码超出范围。");
                if (page != 0 && page != currentPage)
                {
                    DesktopNative.EnsureNonInput(desktop);
                    note.Writer.Write(DesktopNative.TurnPage);
                    note.Writer.Write(page);
                    note.Writer.Flush();
                    ReadAcknowledgement();
                }
                return ReadFrame(surface);
            }, 5500);
        }

        private Bitmap ReadFrame(bool surface)
        {
            DesktopNative.EnsureNonInput(desktop);
            if (!note.Alive) throw new IOException("便笺已关闭。");
            int size = DesktopNative.Width * DesktopNative.Height * 4;
            byte[] pixels;
            if (surface)
            {
                note.Writer.Write(DesktopNative.ReadSurface);
                note.Writer.Flush();
                pixels = note.Reader.ReadBytes(size);
            }
            else pixels = ReadWindow(size);
            DesktopNative.EnsureNonInput(desktop);
            if (!note.Alive || pixels.Length != size || !DesktopNative.Digest(pixels).SequenceEqual(expected))
                throw new IOException("便笺画面在传输时失效。");
            return ToBitmap(pixels);
        }

        private byte[] ReadWindow(int size)
        {
            if (!frames.Started)
            {
                try { frames.Connect(job, key, true); }
                catch { Stop(); throw; }
                frames.Writer.Write(window);
                frames.Writer.Write(note.Child.pid);
                frames.Writer.Write(note.Child.tid);
            }
            frames.Writer.Write(expected);
            frames.Writer.Flush();
            if (!frames.Reader.ReadBoolean())
                throw new InvalidOperationException("暂未取得当前版本的便笺画面，请稍后重试。");
            return frames.Reader.ReadBytes(size);
        }

        private static Bitmap ToBitmap(byte[] pixels)
        {
            var bitmap = new Bitmap(DesktopNative.Width, DesktopNative.Height, PixelFormat.Format32bppRgb);
            try
            {
                BitmapData data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height),
                    ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                try { Marshal.Copy(pixels, 0, data.Scan0, pixels.Length); }
                finally { bitmap.UnlockBits(data); }
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }

        private bool IsStopped { get { return Volatile.Read(ref stopping) != 0; } }

        private void ThrowIfStopped()
        {
            if (IsStopped) throw new InvalidOperationException("独立便笺已停止。");
        }

        private Bitmap Call(Func<Bitmap> action, int timeout)
        {
            lock (calls)
            {
                ThrowIfStopped();
                var result = new TaskCompletionSource<Bitmap>();
                Action command = delegate
                {
                    try
                    {
                        ThrowIfStopped();
                        result.SetResult(action());
                    }
                    catch (Exception error)
                    {
                        if (error is IOException || error is ObjectDisposedException || error is InvalidDataException) Stop();
                        result.SetException(error);
                    }
                };
                try { commands.Add(command); }
                catch (InvalidOperationException) { ThrowIfStopped(); throw; }
                try
                {
                    if (!result.Task.Wait(timeout))
                    {
                        Stop();
                        result.Task.ContinueWith(t =>
                        {
                            if (t.IsFaulted) { t.Exception.Handle(error => true); return; }
                            if (t.Result != null) t.Result.Dispose();
                        }, TaskScheduler.Default);
                        throw new TimeoutException("便笺响应超时，已停止该任务。");
                    }
                }
                catch (AggregateException failure)
                {
                    Exception reason = failure.GetBaseException();
                    if (reason is Win32Exception)
                        throw new InvalidOperationException("独立桌面操作失败，系统错误 " + ((Win32Exception)reason).NativeErrorCode + "。", reason);
                    if (reason is IOException || reason is ObjectDisposedException)
                        throw new InvalidOperationException("独立便笺连接已关闭。", reason);
                    throw new InvalidOperationException(reason.Message, reason);
                }
                Bitmap frame = result.Task.Result;
                if (IsStopped)
                {
                    if (frame != null) frame.Dispose();
                    ThrowIfStopped();
                }
                return frame;
            }
        }

        private void Run()
        {
            try
            {
                while (!commands.IsCompleted)
                {
                    Action command;
                    if (commands.TryTake(out command, 1000)) command();
                    if ((note.Started && !note.Alive) || (frames.Started && !frames.Alive)) Stop();
                }
            }
            finally
            {
                Stop();
                bool cleaned = frames.Close() & note.Close();
                if (desktop != IntPtr.Zero) cleaned &= DesktopNative.CloseDesktop(desktop);
                state = cleaned ? "已停止" : "清理待确认";
            }
        }

        private void Stop()
        {
            if (Interlocked.Exchange(ref stopping, 1) != 0) return;
            state = "停止中";
            job.Dispose(); // Kill-on-close also releases pending reads.
            commands.CompleteAdding();
        }

        public void Dispose()
        {
            Stop();
            if (thread.IsAlive && !thread.Join(2500)) state = "清理待确认";
        }
    }
}
