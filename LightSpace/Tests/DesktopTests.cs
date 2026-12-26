using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using LightSpace;

internal static class DesktopTests
{
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenDesktop(string name, uint flags, bool inherit, uint access);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static T Field<T>(DesktopTask task, string field)
    {
        return (T)typeof(DesktopTask).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(task);
    }

    private static byte[] Inspect(Bitmap frame)
    {
        using (frame)
        {
            Require(frame.Width == 960 && frame.Height == 600, "Frame size");
            Require(frame.GetPixel(3, 200).ToArgb() == Color.FromArgb(43,95,197).ToArgb(), "Left stripe");
            return DesktopNative.Digest(frame);
        }
    }

    private static void CheckClosed(string name, Process worker)
    {
        Require(worker.WaitForExit(3000), "Worker remained alive");
        var watch = Stopwatch.StartNew();
        do
        {
            IntPtr desktop = OpenDesktop(name, 0, false, 0x40);
            if (desktop == IntPtr.Zero)
            {
                Require(Marshal.GetLastWin32Error() == 2, "Could not verify desktop cleanup");
                return;
            }
            DesktopNative.CloseDesktop(desktop);
            Thread.Sleep(20);
        } while (watch.ElapsedMilliseconds < 1500);
        throw new Exception("Desktop remained open");
    }

    private static void Exercise(string preview)
    {
        var session = DesktopTask.Start();
        string name = DesktopNative.DesktopName(Field<Guid>(session, "key"));
        uint pid = session.NoteProcessId;
        Require(pid != DesktopNative.GetCurrentProcessId(), "Expected a separate process");
        using (var worker = Process.GetProcessById((int)pid))
        {
            using (session)
            {
                Require(session.IsValid, "New session is not running");
                IntPtr isolated = OpenDesktop(name, 0, false, 0x41);
                Require(isolated != IntPtr.Zero, "Could not verify desktop identity");
                try { DesktopNative.EnsureNonInput(isolated); }
                finally { DesktopNative.CloseDesktop(isolated); }
                Require(session.FrameProcessId == 0, "Capture process started before an observation");
                byte[] initial = Inspect(session.Capture());
                Require(session.FrameProcessId != pid && session.FrameProcessId != 0, "Expected a separate frame reader");
                session.SetNote("本周安排", "周二 · 核对项目里程碑\n周三 · 整理访谈笔记\n周五 · 复盘并更新任务清单\n\n本页使用模拟数据。");
                byte[] second = Inspect(session.Capture());
                Require(!initial.SequenceEqual(second), "Old frame replayed");
                using (var frame = session.Capture())
                {
                    Require(second.SequenceEqual(DesktopNative.Digest(frame)), "Same note changed");
                    if (preview != null)
                        using (var output = new FileStream(preview, FileMode.CreateNew, FileAccess.Write))
                            frame.Save(output, ImageFormat.Png);
                }
                Console.WriteLine("PASS: live note, revision and repeated frame");
                session.SetNote("分页测试", String.Concat(Enumerable.Repeat("示例文字 🌱 中文与 Latin digits 1234567890。\r\n", 45)));
                Require(session.PageCount > 1 && session.Page == 1, "Expected text pagination");
                byte[] front = Inspect(session.Capture());
                byte[] last = Inspect(session.Capture(session.PageCount));
                Require(!last.SequenceEqual(front), "Page unchanged");
                Require(front.SequenceEqual(Inspect(session.Capture(1))), "First page changed");
                Console.WriteLine("PASS: {0} pages, navigation and Unicode", session.PageCount);
                foreach (var bad in new[] { "bad\ntitle", "bad\u2028title", new String('X', 81), "\ud800" })
                {
                    bool rejected = false;
                    try { session.SetNote(bad, "x"); } catch (ArgumentException) { rejected = true; }
                    Require(rejected, "Invalid title accepted");
                }
                foreach (var bad in new[] { "bad\0text", new String('X', 2001), "\udcff" })
                {
                    bool rejected = false;
                    try { session.SetNote("标题", bad); } catch (ArgumentException) { rejected = true; }
                    Require(rejected, "Invalid body accepted");
                }
                foreach (int page in new[] { 0, session.PageCount + 1 })
                {
                    bool rejected = false;
                    try { using (session.Capture(page)) { } } catch (InvalidOperationException) { rejected = true; }
                    Require(rejected, "Invalid page accepted");
                }
                Require(front.SequenceEqual(Inspect(session.Capture())), "Invalid write or page changed state");
                Console.WriteLine("PASS: rejected invalid edits and page indices without changing the note");
                byte[] expected = Field<byte[]>(session, "expected");
                expected[0] ^= 1;
                bool stale = false;
                try { using (session.Capture()) { } }
                catch (InvalidOperationException ex) { stale = ex.Message.Contains("当前版本"); }
                finally { expected[0] ^= 1; }
                Require(stale && front.SequenceEqual(Inspect(session.Capture())), "Mismatching frame accepted or reader did not recover");
                Console.WriteLine("PASS: mismatching digest rejected, next frame usable");
                session.SetNote(new String('长', 80), new String('汉', 2000));
                Require(session.PageCount > 1, "Long Chinese note not paginated");
                Inspect(session.Capture(session.PageCount));
                session.SetNote("换行", new String('\n', 2000));
                Inspect(session.Capture());
                session.SetNote("制表", new String('\t', 2000));
                Inspect(session.Capture());
                Console.WriteLine("PASS: title/body and whitespace boundaries");
            }
            CheckClosed(name, worker);
            Require(!session.IsValid && session.Status == "已停止", "Unexpected cleanup state: " + session.Status);
            Console.WriteLine("PASS: child stopped and desktop gone");
        }
    }

    private static void ConcurrentStop()
    {
        using (var session = DesktopTask.Start())
        using (var worker = Process.GetProcessById((int)session.NoteProcessId))
        {
            string name = DesktopNative.DesktopName(Field<Guid>(session, "key"));
            bool delivered = false;
            Exception error = null;
            var thread = new Thread(new ThreadStart(delegate
            {
                try { using (session.Capture()) delivered = true; }
                catch (Exception ex) { error = ex; }
            }));
            thread.Start();
            Require(SpinWait.SpinUntil(() => session.FrameProcessId != 0, 5000), "Frame process did not start");
            session.Dispose();
            Require(thread.Join(5000), "Frame call not released after stop");
            Require(!delivered && error is InvalidOperationException, "Frame delivered after stop");
            CheckClosed(name, worker);
            Console.WriteLine("PASS: stop interrupts capture and reclaims its desktop");
        }
    }

    private static void ChildExit(bool terminateReader)
    {
        using (var session = DesktopTask.Start())
        using (var worker = Process.GetProcessById((int)session.NoteProcessId))
        {
            string name = DesktopNative.DesktopName(Field<Guid>(session, "key"));
            Inspect(session.Capture());
            using (var frames = Process.GetProcessById((int)session.FrameProcessId))
            {
                var target = terminateReader ? frames : worker;
                Require(String.Equals(target.MainModule.FileName, Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "LightSpace.Desktop.exe"), StringComparison.OrdinalIgnoreCase), "Unexpected worker path");
                target.Kill();
                Require(target.WaitForExit(3000), "Fixture process did not exit");
                if (!terminateReader)
                {
                    bool rejected = false;
                    try { using (session.Capture()) { } } catch (InvalidOperationException) { rejected = true; }
                    Require(rejected, "Old frame returned after note disappeared");
                }
                Require(SpinWait.SpinUntil(() => !session.IsValid && session.Status == "已停止", 5000), "Dead child left sibling running");
                Require(frames.WaitForExit(3000), "Reader remained alive");
            }
            CheckClosed(name, worker);
            Console.WriteLine("PASS: unexpected {0} exit terminates sibling", terminateReader ? "reader" : "renderer");
        }
    }

    private static void SeparateWorkspaces()
    {
        using (var first = DesktopTask.Start())
        using (var second = DesktopTask.Start())
        {
            Require(first.NoteProcessId != second.NoteProcessId &&
                Field<Guid>(first, "key") != Field<Guid>(second, "key"), "Shared desktop or process");
            first.SetNote("同名便笺", "A · 模拟甲");
            second.SetNote("同名便笺", "B · 模拟乙");
            byte[] a = Inspect(first.Capture());
            byte[] b = Inspect(second.Capture());
            Require(!a.SequenceEqual(b), "Cross-workspace capture");
            first.SetNote("同名便笺", "C · 单独更新");
            Require(!a.SequenceEqual(Inspect(first.Capture())), "First workspace did not refresh");
            first.Dispose();
            Require(b.SequenceEqual(Inspect(second.Capture())), "Second workspace affected");
        }
        Console.WriteLine("PASS: independent desktops, same title, independent cleanup");
    }

    private static void OrphanFixture()
    {
        using (var session = DesktopTask.Start())
        {
            Inspect(session.Capture());
            Console.WriteLine("{0} {1} {2}", DesktopNative.DesktopName(Field<Guid>(session, "key")),
                              session.NoteProcessId, session.FrameProcessId);
            Console.Out.Flush();
            Thread.Sleep(20000);
        }
    }

    private static void BrokerExit()
    {
        var start = new ProcessStartInfo(typeof(DesktopTests).Assembly.Location, "--crash-fixture")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        };
        using (var broker = Process.Start(start))
        {
            try
            {
                var line = broker.StandardOutput.ReadLineAsync();
                Require(line.Wait(15000) && !String.IsNullOrWhiteSpace(line.Result), "Broker fixture startup failed");
                string[] values = line.Result.Split(' ');
                using (var note = Process.GetProcessById(Int32.Parse(values[1])))
                using (var frames = Process.GetProcessById(Int32.Parse(values[2])))
                {
                    Require(!note.HasExited && !frames.HasExited, "Broker fixture windows not ready");
                    broker.Kill();
                    Require(broker.WaitForExit(3000), "Broker fixture still running");
                    Require(frames.WaitForExit(3000), "Orphaned frame reader");
                    CheckClosed(values[0], note);
                }
            }
            finally { if (!broker.HasExited) broker.Kill(); }
        }
        Console.WriteLine("PASS: abrupt broker exit reaped both workers and desktop");
    }

    private static void Measure()
    {
        var watch = Stopwatch.StartNew();
        using (var session = DesktopTask.Start())
        using (var note = Process.GetProcessById((int)session.NoteProcessId))
        using (var manager = Process.GetCurrentProcess())
        {
            long startup = watch.ElapsedMilliseconds;
            session.SetNote("性能样本", "模拟文字，仅用于本地测量。");
            watch.Restart();
            using (session.Capture()) { }
            long first = watch.ElapsedMilliseconds;
            using (var reader = Process.GetProcessById((int)session.FrameProcessId))
            {
                long[] durations = new long[30];
                for (int i = 0; i < durations.Length; i++)
                {
                    watch.Restart();
                    using (session.Capture()) { }
                    durations[i] = watch.ElapsedMilliseconds;
                }
                Array.Sort(durations);
                Console.WriteLine("Start {0} ms, first {1} ms, 30 frames P50 {2} ms, P95 {3} ms", startup, first, durations[14], durations[28]);
                Console.WriteLine("Working sets MiB: note {0:F1}, reader {1:F1}, test broker {2:F1}",
                    note.WorkingSet64 / 1048576.0, reader.WorkingSet64 / 1048576.0, manager.WorkingSet64 / 1048576.0);
            }
        }
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 1 && args[0] == "--crash-fixture") { OrphanFixture(); return 0; }
            if (args.Length == 1 && args[0] == "--measure") { Measure(); return 0; }
            IntPtr fg = GetForegroundWindow();
            Exercise(args.Length == 1 ? args[0] : null);
            ConcurrentStop();
            ChildExit(true);
            ChildExit(false);
            SeparateWorkspaces();
            BrokerExit();
            Console.WriteLine("Foreground unchanged before/after: {0}", fg == GetForegroundWindow() && fg != IntPtr.Zero);
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
