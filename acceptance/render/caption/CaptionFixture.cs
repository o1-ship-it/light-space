// Test-only host and marker. Build twice so exactly one process has the random target name.
using System;
using System.Text;
#if !CAPTION_HOST
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
#endif

namespace LightSpace.Tests
{
#if CAPTION_HOST
    internal static class CaptionHost
    {
        private static int Main(string[] args)
        {
            if (args.Length != 1 || args[0] != "--synthetic-only") return 2;
            try { CaptionFixture.Supervise(); return 0; }
            catch (Exception e)
            {
                Console.Error.WriteLine(e is InvalidOperationException ? e.Message : e.GetType().Name);
                return 1;
            }
        }
    }
#else
    public static class CaptionFixture
    {
        private static readonly Color Red = Color.FromArgb(209, 43, 92);
        private static readonly Color Cyan = Color.FromArgb(46, 212, 163);
        // Deliberately asymmetric physical insets. The frame is outside the
        // client area as reported by USER, not a rectangle painted inside it.
        private static readonly Rectangle Pane = new Rectangle(11, 23, 222, 104);
        private static Sample outlined;
        private static string desktop, process;
        private static int failed;
        private static bool covered;
        private static Sample first, second;

        private static void Require(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException(reason);
        }

        private static void CheckSession()
        {
            using (var user = WindowsIdentity.GetCurrent())
                Require(!user.IsSystem && !user.IsAnonymous &&
                    !new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator),
                    "An ordinary, non-elevated session is required");
            int used;
            var station = new StringBuilder(128);
            Require(GetUserObjectInformation(GetProcessWindowStation(), 2, station, 256, out used) &&
                String.Equals(station.ToString(), "WinSta0", StringComparison.OrdinalIgnoreCase),
                "Unexpected window station");
        }

        // Existing LegacyProcess uses CreateDesktop, explicit lpDesktop on both
        // CreateProcess calls, restricted stdio inheritance, Jobs and timeouts.
        public static void Supervise()
        {
            CheckSession();
            LegacyProcess.Supervise();
        }

        private sealed class Sample : Form
        {
            private readonly bool red;
            private readonly string body;
            private string expected;
            internal bool Uniform;
            internal bool ActivatedOnce;

            protected override bool ShowWithoutActivation { get { return true; } }
            protected override CreateParams CreateParams
            {
                get { var p = base.CreateParams; p.ExStyle |= 0x08000080; return p; }
            }

            internal Sample(bool red, string body = null)
            {
                this.red = red;
                this.body = body;
                ShowInTaskbar = false;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                Bounds = new Rectangle(body == null ? 40 : 320, 40, 240, 140);
            }

            internal void Rename(string caption)
            {
                Require(SetWindowText(Handle, caption), "Cannot set synthetic title");
                expected = caption;
            }

            internal void Verify()
            {
                // Check the caption stored by USER, independently of WinForms' WM_GETTEXT.
                var actual = new StringBuilder(expected.Length + 2);
                Require(IsWindowVisible(Handle) && !ActivatedOnce &&
                    InternalGetWindowText(Handle, actual, actual.Capacity) == expected.Length &&
                    actual.ToString() == expected, "Fixture visibility, activation or full title mismatch");
                if (body != null)
                {
                    Rect r;
                    Require(GetWindowRect(Handle, out r) && !IsIconic(Handle) &&
                        r.Right - r.Left == 240 && r.Bottom - r.Top == 140 && ClientSize == Pane.Size &&
                        PointToScreen(Point.Empty) == new Point(r.Left + Pane.X, r.Top + Pane.Y),
                        "Synthetic non-client area did not match requested insets");
                }
            }

            private static void Border(Graphics g)
            {
                g.FillRectangle(Brushes.Blue, 0, 0, 240, Pane.Top);
                g.FillRectangle(Brushes.Blue, 0, Pane.Top, Pane.Left, Pane.Height);
                g.FillRectangle(Brushes.Blue, Pane.Right, Pane.Top, 240 - Pane.Right, Pane.Height);
                g.FillRectangle(Brushes.Blue, 0, Pane.Bottom, 240, 140 - Pane.Bottom);
                g.FillRectangle(Brushes.Yellow, 23, 6, 43, 9);
            }

            internal void PaintBorder()
            {
                IntPtr dc = GetWindowDC(Handle);
                Require(dc != IntPtr.Zero, "No synthetic window DC");
                try { using (var g = Graphics.FromHdc(dc)) Border(g); }
                finally { ReleaseDC(Handle, dc); }
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                if (body == null) base.OnPaintBackground(e);
            }

            private void Draw(Graphics g)
            {
                if (body != null)
                {
                    if (body == "empty") return;
                    g.FillRectangle(Brushes.Black, 0, 0, Pane.Width, Pane.Height);
                    if (body == "sparse")
                        g.FillRectangle(Brushes.Lime, Pane.Width - 1, Pane.Height - 1, 1, 1);
                    else
                        g.FillRectangle(Brushes.Lime, 45, 39, 35, 18);
                    return;
                }
                g.Clear(red ? Red : Cyan);
                if (Uniform) return;
                g.FillRectangle(red ? Brushes.White : Brushes.Black, red ? 32 : 144, 48, 32, 24);
            }

            protected override void OnPaint(PaintEventArgs e) { Draw(e.Graphics); }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 6 && (m.WParam.ToInt64() & 65535) != 0) ActivatedOnce = true;
                if (body != null)
                {
                    if (m.Msg == 0x83 /* WM_NCCALCSIZE */)
                    {
                        // Both forms of this message start with a proposed RECT.
                        var r = (Rect)Marshal.PtrToStructure(m.LParam, typeof(Rect));
                        r.Left += Pane.Left; r.Top += Pane.Top;
                        r.Right -= 240 - Pane.Right; r.Bottom -= 140 - Pane.Bottom;
                        Marshal.StructureToPtr(r, m.LParam, false);
                        m.Result = IntPtr.Zero;
                        return;
                    }
                    if (m.Msg == 0x85 /* WM_NCPAINT */) { PaintBorder(); m.Result = IntPtr.Zero; return; }
                    if (m.Msg == 0x14 /* WM_ERASEBKGND */) { m.Result = new IntPtr(1); return; }
                }
                if ((m.Msg == 0x317 || m.Msg == 0x318) && m.WParam != IntPtr.Zero)
                {
                    using (var g = Graphics.FromHdc(m.WParam))
                    {
                        if (body != null && m.Msg == 0x317)
                        {
                            Border(g);
                            g.TranslateTransform(Pane.X, Pane.Y);
                        }
                        Draw(g);
                    }
                    m.Result = new IntPtr(1);
                    return;
                }
                base.WndProc(ref m);
            }
        }

        private static void Inspect(bool minimized)
        {
            LegacyProcess.AssertDesktop(desktop);
            first.Verify();
            if (outlined != null) outlined.Verify();
            Require(IsIconic(first.Handle) == minimized, "Unexpected minimize or restore");
            Require(second.Visible == covered, "Unexpected cover visibility");
            if (!covered) return;
            second.Verify();
            Require(!IsIconic(second.Handle), "Cover minimized");
            if (minimized) return;
            Rect a, b;
            Require(GetWindowRect(first.Handle, out a) && GetWindowRect(second.Handle, out b) &&
                a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom &&
                a.Right - a.Left == 240 && a.Bottom - a.Top == 140, "Incomplete overlap");
            IntPtr hwnd = first.Handle;
            for (int i = 0; i < 32 && hwnd != IntPtr.Zero; i++)
            {
                hwnd = GetWindow(hwnd, 3 /* GW_HWNDPREV */);
                if (hwnd == second.Handle) return;
            }
            throw new InvalidOperationException("Cover not above target");
        }

        // Classify unexpected files too. A false success on the old CLI should
        // identify which marked window it captured, even on a rejection case.
        private static string Pixels(string path)
        {
            if (!File.Exists(path)) return "none";
            using (var image = new Bitmap(path))
            {
                if (image.RawFormat.Guid != ImageFormat.Png.Guid || image.Size != new Size(240, 140))
                    return "bad-format";
                if (outlined != null)
                {
                    if (image.GetPixel(4, 4).ToArgb() != Color.Blue.ToArgb() ||
                        image.GetPixel(25, 8).ToArgb() != Color.Yellow.ToArgb()) return "missing-border";
                    int background = image.GetPixel(Pane.X, Pane.Y).ToArgb();
                    bool empty = true, sparse = true, normal = true;
                    for (int y = 0; y < Pane.Height; y++)
                    for (int x = 0; x < Pane.Width; x++)
                    {
                        int rgb = image.GetPixel(Pane.X + x, Pane.Y + y).ToArgb();
                        empty &= rgb == background;
                        sparse &= rgb == (x == Pane.Width - 1 && y == Pane.Height - 1 ? Color.Lime : Color.Black).ToArgb();
                        normal &= rgb == (x >= 45 && x < 80 && y >= 39 && y < 57 ? Color.Lime : Color.Black).ToArgb();
                    }
                    return empty ? "border-only" : sparse ? "sparse" : normal ? "normal" : "wrong-client";
                }
                bool a = true, b = true;
                for (int y = 0; y < 140; y++)
                for (int x = 0; x < 240; x++)
                {
                    int rgb = image.GetPixel(x, y).ToArgb();
                    bool row = y >= 48 && y < 72;
                    a &= rgb == (row && x >= 32 && x < 64 ? Color.White : Red).ToArgb();
                    b &= rgb == (row && x >= 144 && x < 176 ? Color.Black : Cyan).ToArgb();
                }
                return a ? "A" : b ? "B" : "wrong";
            }
        }

        private static string Reason(string error)
        {
            if (error == "") return "none";
            if (error.Contains("Their titles are identical") && error.Contains("(2)") &&
                !error.Contains("solo")) return "identical";
            if (error.Contains("Multiple windows match. Specify a more distinctive")) return "ambiguous";
            if (error.Contains("No matching window")) return "missing";
            if (error.Contains("window is minimized")) return "minimized";
            if (error.Contains("solid-color frame")) return "solid";
            if (error.Contains("selected window title changed")) return "changed";
            if (error.Contains("Cannot verify all matching windows")) return "uncertain";
            if (error.Contains("solid-color")) return "solid";
            if (error.Contains("could not render")) return "no-frame";
            return "other";
        }

        private static void Test(string label, string query, string expected, bool minimized = false)
        {
            LegacyProcess.AssertDesktop(desktop);
            using (var self = Process.GetCurrentProcess())
            {
                var matches = Process.GetProcessesByName(process);
                try { Require(matches.Length == 1 && matches[0].Id == self.Id, "Process name collision"); }
                finally { foreach (var item in matches) item.Dispose(); }
            }
            first.Invoke(new Action(delegate { Inspect(minimized); }));
            string path = Path.Combine(LegacyProcess.Folder, "result.png");
            Require(!File.Exists(path), "Stale output");
            string args = "capture --output result.png --process " + process + ".exe";
            if (query != null) args += " --title \"" + query + "\"";
            try
            {
                var result = LegacyProcess.Cli(desktop, args, "");
                LegacyProcess.AssertDesktop(desktop);
                first.Invoke(new Action(delegate { Inspect(minimized); }));
                string output = result.Output == "" ? "empty" : result.Output.Trim() == path ? "path" : "other";
                string pixels = Pixels(path), error = Reason(result.Error);
                bool success = expected == "A" || expected == "B" || expected == "sparse" || expected == "normal";
                bool ok = success ? result.ExitCode == 0 && output == "path" && error == "none" && pixels == expected :
                    result.ExitCode == 1 && output == "empty" && error == expected && pixels == "none";
                if (label == "shared-prefix")
                    ok &= result.Error.Contains("tail-A") && result.Error.Contains("tail-B") && result.Error.Length < 2300;
                Console.WriteLine("{0} {1} want={2} exit={3} stdout={4} error={5} png={6}",
                    ok ? "PASS" : "FAIL", label, expected, result.ExitCode, output, error, pixels);
                if (!ok) failed++;
            }
            finally { File.Delete(path); }
        }

        private static void Cases()
        {
            Test("process-only", null, "A");
            Test("short-title", "SOLO", "A");
            foreach (string body in new[] { "empty", "sparse", "normal" })
            {
                first.Invoke(new Action(delegate
                {
                    outlined = new Sample(true, body);
                    outlined.Rename("outlined sample");
                    outlined.Show();
                    outlined.Refresh();
                    outlined.PaintBorder();
                }));
                try { Test("border-" + body, "outlined", body == "empty" ? "solid" : body); }
                finally { first.Invoke(new Action(delegate { outlined.Dispose(); outlined = null; })); }
            }
            first.Invoke(new Action(delegate
            {
                second.Rename("solo window");
                second.Show();
                Require(SetWindowPos(second.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x13), "Cover placement failed");
                second.Refresh();
                covered = true;
            }));
            Test("identical", "solo", "identical");
            Test("absent", "does-not-exist", "missing");

            string prefix = "group-" + new string('\u6d4b', 1280);
            first.Invoke(new Action(delegate
            {
                first.Rename("needle A");
                second.Rename(prefix + "-needle B");
            }));
            Test("late-second-match", "needle", "ambiguous");
            first.Invoke(new Action(delegate
            {
                first.Rename(prefix + "-tail-A");
                second.Rename(prefix + "-tail-B");
            }));
            Test("shared-prefix", "group-", "ambiguous");
            Test("covered-tail", "TAIL-a", "A");
            Test("cover-tail", "TAIL-b", "B");
            first.Invoke(new Action(delegate { first.Rename("edge" + new string('a', 1019)); }));
            Test("exact-1023", "edge", "A");
            // A compositor may satisfy PrintWindow without WM_PRINT. A
            // uniform frame exercises the real CLI's 50 ms retry interval.
            // Compare a fixed title and the very same surface with a
            // monotonically changing suffix beyond the old truncation limit.
            int revision=0;
            System.Windows.Forms.Timer update=null;
            first.Invoke(new Action(delegate
            {
                first.Uniform=true;
                first.Rename("changing-"+prefix+"-v0");
                first.Refresh();
            }));
            Test("solid", "changing-", "solid");
            first.Invoke(new Action(delegate {
                update=new System.Windows.Forms.Timer { Interval=10 };
                update.Tick+=delegate {
                    first.Rename("changing-"+prefix+"-v"+(++revision));
                };
                update.Start();
            }));
            try { Test("suffix-mutation", "changing-", "changed"); }
            finally { first.Invoke(new Action(delegate { update.Stop(); update.Dispose(); })); }
            Require(revision>=2,"No title updates observed");
            first.Invoke(new Action(delegate
            {
                first.Uniform=false;
                first.Rename("small");
                ShowWindow(first.Handle, 7 /* SW_SHOWMINNOACTIVE */);
            }));
            Test("minimized", "small", "minimized", true);
            first.Invoke(new Action(delegate
            {
                first.Rename(new string('z', 16383) + "-limit");
                second.Rename("limit visible");
            }));
            Test("read-limit", "limit", "uncertain", true);
        }

        private static void Run(string name)
        {
            const string prefix = "LC_Legacy_";
            Require(name.StartsWith(prefix, StringComparison.Ordinal) &&
                Guid.ParseExact(name.Substring(prefix.Length), "N") != Guid.Empty, "Invalid desktop");
            CheckSession();
            desktop = name;
            LegacyProcess.AssertDesktop(desktop);
            using (var self = Process.GetCurrentProcess()) process = self.ProcessName;
            Require(System.Text.RegularExpressions.Regex.IsMatch(process, "^cc[0-9a-f]{12}$"), "Invalid fixture name");
            Require(SetProcessDpiAwareness(2) == 0, "Cannot confirm physical pixels");
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            using (first = new Sample(true))
            using (second = new Sample(false))
            {
                first.Rename("solo window");
                first.Show();
                first.Refresh();
                Exception failure = null;
                var tests = new Thread(delegate()
                {
                    try { Cases(); }
                    catch (Exception e) { failure = e.GetBaseException(); }
                    finally { first.BeginInvoke(new Action(Application.ExitThread)); }
                }) { IsBackground = true };
                tests.Start();
                Application.Run();
                tests.Join();
                if (failure != null) throw failure;
                Require(failed == 0, "One or more caption checks failed");
            }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length != 2 || args[0] != "--fixture") return 2;
            try
            {
                Console.OutputEncoding = new UTF8Encoding(false);
                Run(args[1]);
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e is InvalidOperationException ? e.Message : e.GetType().Name);
                return 1;
            }
        }

        [DllImport("user32.dll")] private static extern IntPtr GetProcessWindowStation();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(IntPtr h, int field, StringBuilder value, int bytes, out int used);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowText(IntPtr hwnd, string text);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int InternalGetWindowText(IntPtr hwnd, StringBuilder text, int size);
        [StructLayout(LayoutKind.Sequential)] private struct Rect { internal int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect bounds);
        [DllImport("user32.dll")] private static extern IntPtr GetWindowDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int how);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint key);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("shcore.dll")] private static extern int SetProcessDpiAwareness(int awareness);
    }
#endif
}
