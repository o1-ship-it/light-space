using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace LightSpace
{
    // Three processes: supervisor (foreground handle samples only), checker
    // and a pair of synthetic windows. The last two share a non-input desktop.
    internal static class WindowChecks
    {
        private const string Caption = "LS identical synthetic windows";
        private static readonly string Exe = typeof(WindowChecks).Assembly.Location;

        private static void Assert(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException(label);
        }

        private static Process Run(string arguments)
        {
            return Process.Start(new ProcessStartInfo(Exe, arguments)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardErrorEncoding = Encoding.UTF8, StandardOutputEncoding = Encoding.UTF8
            });
        }

        private sealed class Sample : Form
        {
            protected override bool ShowWithoutActivation { get { return true; } }
            internal bool Solid;
            internal int Prints;
            protected override void WndProc(ref Message message)
            {
                if (message.Msg==0x0317) Prints++;
                base.WndProc(ref message);
            }
            internal Sample(Color color)
            {
                Text = Caption;
                ShowInTaskbar = false;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                Bounds = new Rectangle(40, 40, 240, 140);
                BackColor = color;
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(BackColor);
                if (!Solid) e.Graphics.FillRectangle(Brushes.White, 56, 56, 16, 16);
            }
            internal void Recreate() { RecreateHandle(); }
        }

        private static void Fixture(string id)
        {
            var desktop = OpenDesktop(id, 0, false, 0x01FF);
            Bind(desktop, id);
            using (var a = new Sample(Color.Firebrick))
            using (var b = new Sample(Color.SeaGreen))
            {
                a.Show();
                b.Show();
                a.Refresh();
                b.Refresh();
                Assert(a.Bounds == b.Bounds, "fixture geometry mismatch");
                Console.WriteLine(a.Handle.ToInt64() + " " + b.Handle.ToInt64());
                var commands = new Thread(delegate()
                {
                    for (;;)
                    {
                        string command = Console.ReadLine();
                        if (command == null || command == "quit")
                        {
                            a.BeginInvoke(new Action(Application.ExitThread));
                            return;
                        }
                        a.Invoke(new Action(delegate
                        {
                            if (command=="prints") { Console.WriteLine(a.Prints); return; }
                            switch (command)
                            {
                                case "blue": a.BackColor = Color.RoyalBlue; break;
                                case "rename": a.Text = "LS changed"; break;
                                case "restore": a.Text = Caption; break;
                                case "hide": a.Hide(); break;
                                case "show": a.Show(); break;
                                case "minimize": ShowWindow(a.Handle, 7); break;
                                case "restoreSize": ShowWindow(a.Handle, 4); break;
                                case "protect":
                                    Console.WriteLine(SetWindowDisplayAffinity(a.Handle, 0x11) ? "protected" : "unsupported");
                                    return;
                                case "unprotect": SetWindowDisplayAffinity(a.Handle, 0); break;
                                case "black": a.Solid = true; a.BackColor = Color.Black; break;
                                case "white": a.Solid = true; a.BackColor = Color.White; break;
                                case "solidColor": a.Solid = true; a.BackColor = Color.OrangeRed; break;
                                case "repaint": a.Solid = false; a.BackColor = Color.DarkOrchid; break;
                                case "recreate": a.Recreate(); break;
                                case "framed":
                                    a.FormBorderStyle = FormBorderStyle.FixedSingle;
                                    a.Solid = true;
                                    a.BackColor = Color.Black;
                                    a.Refresh();
                                    Console.WriteLine(a.Handle.ToInt64());
                                    return;
                                default: throw new ArgumentException("unknown test command");
                            }
                            a.Refresh();
                            Console.WriteLine("ok");
                        }));
                    }
                });
                commands.IsBackground = true;
                commands.Start();
                Application.Run();
            }
        }

        private static void Bind(IntPtr desktop, string name)
        {
            Assert(desktop != IntPtr.Zero && SetThreadDesktop(desktop), "cannot bind isolated desktop");
            int used;
            var actual = new StringBuilder(128);
            Assert(GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, actual, 256, out used)
                && actual.ToString() == name, "isolated desktop mismatch");
            int input;
            Assert(GetUserObjectInformation(desktop, 6, out input, sizeof(int), out used) && input == 0,
                "test requires a non-input desktop");
        }

        private static string Command(Process fixture, string command)
        {
            fixture.StandardInput.WriteLine(command);
            string result = fixture.StandardOutput.ReadLine();
            Assert(result != null && (command == "protect" || command=="prints" || command == "framed" ||
                result == "ok"), "fixture control failed");
            return result;
        }

        private static WindowTarget Find(Process fixture, IntPtr handle)
        {
            foreach (var target in WindowTarget.List(fixture.Id))
                if (target.Handle == handle) return target;
            throw new Exception("specific fixture could not be enumerated");
        }

        private static void ColorCheck(WindowLease lease, Color color)
        {
            using (var image = lease.Capture())
            {
                Assert(image.GetPixel(20,20).ToArgb() == color.ToArgb(), "wrong target or stale color");
                Assert(image.GetPixel(64,64).ToArgb() == Color.White.ToArgb(),
                    "missing identity marker for " + color.Name + " actual=" + image.GetPixel(64,64).ToArgb().ToString("X8") +
                    " method=" + lease.Source + " status=" + lease.Quality);
                Assert(lease.Source != "" && lease.Quality != "", "missing frame metadata");
            }
            Console.WriteLine("PASS " + color.Name + " marker + " + lease.Source);
        }

        private static void Reject(Action action, params FrameError[] codes)
        {
            try { action(); }
            catch (FrameException e)
            {
                Assert(Array.IndexOf(codes, e.Code) >= 0, "unexpected rejection " + e.Code);
                Console.WriteLine("PASS rejected " + e.Code);
                return;
            }
            throw new InvalidOperationException("unexpected success: " + codes[0]);
        }

        private static bool IsBelow(IntPtr window, IntPtr other)
        {
            for (int i = 0; i < 32 && window != IntPtr.Zero; i++)
            {
                window = GetWindow(window, 3 /* GW_HWNDPREV */);
                if (window == other) return true;
            }
            return false;
        }

        private static void CheckFrame(Process fixture, IntPtr first, IntPtr second)
        {
            var one = Find(fixture, first);
            var two = Find(fixture, second);
            Assert(one.Title == two.Title && one.Title == Caption && one.Description != two.Description, "ambiguous picker");
            Assert(IsBelow(first, second) || IsBelow(second, first), "fixture z order unavailable");
            Reject(delegate { one.Match(two.Fingerprint); }, FrameError.InvalidTarget);
            Console.WriteLine("PASS identical titles remain distinct in picker");
            using (var red = WindowLease.Open(one))
            using (var green = WindowLease.Open(two))
            {
                ColorCheck(red, Color.Firebrick);
                ColorCheck(green, Color.SeaGreen);
                Command(fixture, "blue");
                ColorCheck(red, Color.RoyalBlue);
                Command(fixture, "rename");
                Reject(delegate { using (red.Capture()) { } }, FrameError.TitleChanged);
                Reject(delegate { using (WindowLease.Open(one)) { } }, FrameError.TitleChanged);
                Command(fixture, "restore");
                Assert(!red.IsValid && green.IsValid, "unexpected lease validity");
                ColorCheck(green, Color.SeaGreen);
                green.Dispose();
                Reject(delegate { using (green.Capture()) { } }, FrameError.Cancelled);
            }
            using (var changing = WindowLease.Open(Find(fixture, first)))
            {
                Command(fixture, "rename");
                Command(fixture, "restore");
                Assert(SpinWait.SpinUntil(delegate { return !changing.IsValid; }, 1500), "missed transient rename");
                Reject(delegate { using (changing.Capture()) { } }, FrameError.TitleChanged);
            }
            using (var minimized = WindowLease.Open(Find(fixture, first)))
            {
                Command(fixture, "minimize");
                Assert(IsIconic(first), "fixture did not minimize");
                Reject(delegate { using (minimized.Capture()) { } }, FrameError.Minimized, FrameError.Hidden);
                Assert(IsIconic(first), "capture unexpectedly restored a window");
                Command(fixture, "restoreSize");
            }
            using (var hidden = WindowLease.Open(Find(fixture, first)))
            {
                Command(fixture, "hide");
                Reject(delegate { using (hidden.Capture()) { } }, FrameError.Hidden);
                Command(fixture, "show");
            }
            using (var protection = WindowLease.Open(Find(fixture, first)))
            {
                if (Command(fixture, "protect") == "protected")
                {
                    Reject(delegate { using (protection.Capture()) { } }, FrameError.Protected);
                    Command(fixture, "unprotect");
                }
                else Console.WriteLine("SKIP display affinity unavailable on this desktop");
            }
            using (var blank = WindowLease.Open(Find(fixture, first)))
            {
                Command(fixture, "black");
                string log=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"render-attempts");
                for (int stop=1;stop<=3;stop++)
                {
                    int checks=0,before=Int32.Parse(Command(fixture,"prints")),prior=File.ReadAllText(log).Length;
                    Reject(delegate {
                        using (blank.Capture(delegate {
                            if (++checks==stop) throw new FrameException(FrameError.Cancelled);
                        })) { }
                    },FrameError.Cancelled);
                    int rendered=Int32.Parse(Command(fixture,"prints"))-before;
                    int calls=File.ReadAllText(log).Length-prior;
                    Assert(checks==stop && calls==stop-1,"Print continued across revocation or new workers reused old grants");
                    Console.WriteLine("PASS shared print denied at {0}, worker calls {1}, target received {2} WM_PRINT",
                        stop,calls,rendered);
                }
                Reject(delegate { using (blank.Capture()) { } }, FrameError.Blank);
                Command(fixture, "white");
                Reject(delegate { using (blank.Capture()) { } }, FrameError.Blank);
                Command(fixture, "solidColor");
                using (var uniform = blank.Capture())
                    Assert(uniform.GetPixel(20,20).ToArgb() == Color.OrangeRed.ToArgb() &&
                        blank.Quality.Contains("单色"), "single-color frame lacks warning");
                Console.WriteLine("PASS solid nonblank frame flagged");
                Command(fixture, "repaint");
                ColorCheck(blank, Color.DarkOrchid);
            }
            using (var stale = WindowLease.Open(Find(fixture, first)))
            {
                Command(fixture, "recreate");
                Reject(delegate { using (stale.Capture()) { } }, FrameError.InvalidTarget, FrameError.Hidden);
                Assert(!stale.IsValid, "stale window still valid");
            }
            // Use the new handle only after rejecting the old lease. A real
            // caption must neither rescue a black body nor hide the warning.
            var outlined = new IntPtr(Int64.Parse(Command(fixture, "framed")));
            using (var framed = WindowLease.Open(Find(fixture, outlined)))
            {
                Reject(delegate { using (framed.Capture()) { } }, FrameError.Blank);
                Command(fixture, "solidColor");
                using (var image = framed.Capture())
                {
                    int rgb = Color.OrangeRed.ToArgb();
                    bool border = false;
                    for (int y = 0; y < image.Height && !border; y++)
                    for (int x = 0; x < image.Width && !border; x++)
                        border = image.GetPixel(x, y).ToArgb() != rgb;
                    Assert(border && image.GetPixel(image.Width / 2, image.Height / 2).ToArgb() == rgb &&
                        framed.Quality.Contains("单色"), "caption or single-color client warning missing");
                }
                Console.WriteLine("PASS framed black client rejected and colored client flagged");
            }
            using (var closed = WindowLease.Open(Find(fixture, second)))
            {
                fixture.StandardInput.Close();
                Assert(fixture.WaitForExit(2500), "fixture failed to exit");
                Assert(!closed.IsValid, "dead process still valid");
                Reject(delegate { using (closed.Capture()) { } }, FrameError.InvalidTarget, FrameError.Hidden);
                Assert(WindowTarget.List(fixture.Id).Length == 0, "dead process still enumerated");
                Console.WriteLine("PASS exited process absent");
            }
        }

        private static void CheckGraphics(Process fixture, IntPtr first, IntPtr second)
        {
            foreach (var handle in new[] { first, second })
            using (var lease = WindowLease.Open(Find(fixture, handle)))
            {
                try
                {
                    ColorCheck(lease, handle == first ? Color.Firebrick : Color.SeaGreen);
                    Assert(lease.Source == "Windows Graphics Capture", "unexpected probe source");
                }
                catch (FrameException ex)
                {
                    if (ex.Code != FrameError.Unavailable && ex.Code != FrameError.Timeout &&
                        ex.Code != FrameError.Failed) throw;
                    string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "graphics.status");
                    string status = File.Exists(path) ? File.ReadAllText(path) : ex.Code.ToString();
                    File.Delete(path);
                    Console.WriteLine("UNVERIFIED WGC-only on non-input desktop: " + status);
                }
            }
        }

        private static void Inspect(string id, string mode)
        {
            Bind(CreateDesktop(id, IntPtr.Zero, IntPtr.Zero, 0, 0x01FF, IntPtr.Zero), id);
            using (var fixture = Run("fixture " + id))
            {
                try
                {
                    string reply = fixture.StandardOutput.ReadLine();
                    Assert(reply != null, "fixture startup error: " + (reply == null ? fixture.StandardError.ReadToEnd() : ""));
                    string[] handles = reply.Split(' ');
                    IntPtr first = new IntPtr(Int64.Parse(handles[0]));
                    IntPtr second = new IntPtr(Int64.Parse(handles[1]));
                    if (mode == "blocked") CheckBlocked(fixture, first);
                    else if (mode == "graphics") CheckGraphics(fixture, first, second);
                    else CheckFrame(fixture, first, second);
                }
                finally
                {
                    if (!fixture.HasExited) fixture.StandardInput.Close();
                    if (!fixture.WaitForExit(2500)) fixture.Kill();
                }
            }
        }

        private static void CheckBlocked(Process fixture, IntPtr first)
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "blocked.pid");
            var watch = Stopwatch.StartNew();
            using (var lease = WindowLease.Open(Find(fixture, first)))
            {
                Reject(delegate { using (lease.Capture()) { } }, FrameError.Timeout);
                Assert(watch.ElapsedMilliseconds >= 4800 && watch.ElapsedMilliseconds <= 7500, "unbounded wait");
                CheckStopped(path);
                File.Delete(path);
            }
            foreach (bool rename in new[] { true, false })
            using (var lease = WindowLease.Open(Find(fixture, first)))
            {
                Exception error = null;
                var concurrent = new Thread(delegate()
                {
                    try { using (lease.Capture()) { } }
                    catch (Exception ex) { error = ex; }
                });
                concurrent.Start();
                Assert(SpinWait.SpinUntil(delegate { return File.Exists(path); }, 3000), "blocked worker not running");
                Reject(delegate { using (lease.Capture()) { } }, FrameError.Busy);
                watch.Restart();
                if (rename) Command(fixture, "rename");
                else lease.Dispose();
                Assert(concurrent.Join(1500) && watch.ElapsedMilliseconds < 2000, "cancel timeout");
                var reason = rename ? FrameError.TitleChanged : FrameError.Cancelled;
                Assert(error is FrameException && ((FrameException)error).Code == reason && !lease.IsValid,
                    "inflight frame survived revocation");
                CheckStopped(path);
                File.Delete(path);
                Console.WriteLine("PASS rendered frame withheld on " + reason + " and worker cleaned up");
                if (rename) Command(fixture, "restore");
            }
        }

        private static void CheckStopped(string path)
        {
            int id = Int32.Parse(File.ReadAllText(path));
            try
            {
                using (var process = Process.GetProcessById(id))
                    Assert(process.HasExited, "blocked worker survived exit");
            }
            catch (ArgumentException) { /* Process no longer exists. */ }
        }

        private static void Supervise(string mode)
        {
            string id = "LightSpaceTest_" + Guid.NewGuid().ToString("N");
            IntPtr foreground = GetForegroundWindow();
            bool stable = foreground != IntPtr.Zero;
            using (var test = Run(mode + " " + id))
            {
                Stopwatch watch = Stopwatch.StartNew();
                while (!test.WaitForExit(10))
                {
                    stable &= GetForegroundWindow() == foreground;
                    if (watch.ElapsedMilliseconds > 45000)
                    {
                        test.Kill();
                        throw new TimeoutException("test timeout");
                    }
                }
                Console.Write(test.StandardOutput.ReadToEnd());
                Assert(test.ExitCode == 0, test.StandardError.ReadToEnd());
            }
            stable &= GetForegroundWindow() == foreground;
            Assert(SpinWait.SpinUntil(delegate
            {
                IntPtr desktop = OpenDesktop(id, 0, false, 0x0040);
                int error = Marshal.GetLastWin32Error();
                if (desktop != IntPtr.Zero) CloseDesktop(desktop);
                return desktop == IntPtr.Zero && error == 2;
            }, 2500), "desktop cleanup inconclusive");
            Console.WriteLine("PASS non-input desktop cleanup");
            Assert(stable, "foreground changed or unavailable; inconclusive");
            Console.WriteLine("PASS foreground samples");
        }

        [MTAThread]
        private static int Main(string[] args)
        {
            try
            {
                SetProcessDpiAwareness(args.Length == 2 && args[0] == "fixture" ? 2 : 1);
                Console.OutputEncoding = new UTF8Encoding(false);
                if (args.Length == 0) Supervise("inspect");
                else if (args.Length == 1 && args[0] == "--blocked") Supervise("blocked");
                else if (args.Length == 1 && args[0] == "--graphics") Supervise("graphics");
                else
                {
                    const string prefix = "LightSpaceTest_";
                    Assert(args.Length == 2 && args[1].StartsWith(prefix, StringComparison.Ordinal) &&
                        Guid.ParseExact(args[1].Substring(prefix.Length), "N") != Guid.Empty, "bad test desktop name");
                    if (args[0] == "fixture") Fixture(args[1]);
                    else Inspect(args[1], args[0]);
                }
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }

        [DllImport("shcore.dll")] private static extern int SetProcessDpiAwareness(int awareness);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr security);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenDesktop(string name, uint flags, bool inherit, uint access);
        [DllImport("user32.dll")] private static extern bool SetThreadDesktop(IntPtr desktop);
        [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint flag);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint tid);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder value, int length, out int needed);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(IntPtr handle, int index, out int value, int length, out int needed);
    }
}
