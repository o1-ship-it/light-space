using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Fields = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace.Tests
{
    internal static class LegacyChecks
    {
        private const string Caption = "LC synthetic primary";
        private static readonly Color Red = Color.FromArgb(209, 43, 92);
        private static readonly Color Cyan = Color.FromArgb(46, 212, 163);
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        private static string id, process;
        private static int failures;

        private sealed class Sample : Form
        {
            internal volatile bool Solid;
            protected override bool ShowWithoutActivation { get { return true; } }
            internal Sample(Color color)
            {
                Text = Caption;
                BackColor = color;
                ShowInTaskbar = false;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                Bounds = new Rectangle(40, 40, 240, 140);
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(BackColor);
                if (!Solid) e.Graphics.FillRectangle(BackColor == Red ? Brushes.White : Brushes.Black, 48, 48, 32, 32);
            }
        }

        private static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        private static void CheckImage(Stream stream, Color expected)
        {
            using (var image = new Bitmap(stream))
            {
                Require(image.RawFormat.Guid == ImageFormat.Png.Guid && image.Size == new Size(240, 140),
                    "unexpected format or dimensions");
                int marker = (expected == Red ? Color.White : Color.Black).ToArgb();
                Require(image.GetPixel(20, 20).ToArgb() == expected.ToArgb(), "wrong background");
                if (image.GetPixel(64, 64).ToArgb() != marker)
                {
                    int background = 0, marks = 0;
                    for (int y = 0; y < image.Height; y++)
                    for (int x = 0; x < image.Width; x++)
                    {
                        int pixel = image.GetPixel(x, y).ToArgb();
                        if (pixel == expected.ToArgb()) background++;
                        if (pixel == marker) marks++;
                    }
                    throw new InvalidOperationException("missing contrasting pixel marker, background=" +
                        background + "/33600 marker=" + marks + "/1024");
                }
            }
        }

        private static void CheckCli(string title, string reason, Color color)
        {
            string path = Path.Combine(LegacyProcess.Folder, "result.png");
            Require(!File.Exists(path), "stale output file");
            try
            {
                string command = "capture --output result.png --process " + process + ".exe";
                if (title != null) command += " --title \"" + title + "\"";
                var run = LegacyProcess.Cli(id, command, "");
                if (reason == null)
                {
                    Require(run.ExitCode == 0 && run.Error == "" && run.Output.Trim() == path &&
                        File.Exists(path), "expected exit 0 and new PNG");
                    using (var file = File.OpenRead(path)) CheckImage(file, color);
                }
                else
                {
                    Require(run.ExitCode == 1 && run.Output == "" && !File.Exists(path),
                        "expected exit 1 without PNG");
                    Require(run.Error.Contains(reason), "incorrect CLI failure reason");
                    ObserveDiagnostic("CLI", run.Error);
                }
            }
            finally { File.Delete(path); }
        }

        private static Fields Result(string line, int expected)
        {
            var reply = (Fields)Json.DeserializeObject(line);
            Require((string)reply["jsonrpc"] == "2.0" && (int)reply["id"] == expected &&
                !reply.ContainsKey("error"), "invalid JSON-RPC response");
            return (Fields)reply["result"];
        }

        private static void ObserveDiagnostic(string channel, string text)
        {
            if (text.Contains("Multiple windows match"))
                Require(!text.Contains(Caption) && text.Contains("(2)") && text.Contains("identical"),
                    channel + " ambiguous titles must be counted, not disclosed");
        }

        private static void CheckMcp(string title, string reason, Color color)
        {
            var args = new Fields { { "process", process } };
            if (title != null) args.Add("title", title);
            var input = new StringBuilder();
            input.AppendLine(Json.Serialize(new { jsonrpc = "2.0", id = 1, method = "initialize",
                @params = new { protocolVersion = "2025-06-18", capabilities = new { },
                    clientInfo = new { name = "legacy-check", version = "1" } } }));
            input.AppendLine(Json.Serialize(new { jsonrpc = "2.0", method = "notifications/initialized" }));
            input.AppendLine(Json.Serialize(new { jsonrpc = "2.0", id = 2, method = "tools/list" }));
            input.AppendLine(Json.Serialize(new { jsonrpc = "2.0", id = 3, method = "tools/call",
                @params = new { name = "capture_window", arguments = args } }));
            var run = LegacyProcess.Cli(id, "mcp", input.ToString());
            Require(run.ExitCode == 0 && run.Error == "", "MCP process failed");
            var lines = run.Output.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            Require(lines.Length == 3, "unexpected MCP reply count");
            var init = Result(lines[0], 1);
            Require((string)init["protocolVersion"] == "2025-06-18" &&
                (string)((Fields)init["serverInfo"])["name"] == "light-capture", "legacy handshake changed");
            var tools = (object[])Result(lines[1], 2)["tools"];
            var names = new HashSet<string>();
            foreach (Fields tool in tools)
            {
                names.Add((string)tool["name"]);
                var schema = (Fields)tool["inputSchema"];
                var properties = (Fields)schema["properties"];
                if ((string)tool["name"] == "capture_window")
                {
                    var required = (object[])schema["required"];
                    Require(required.Length == 1 && (string)required[0] == "process" &&
                        properties.ContainsKey("process") && properties.ContainsKey("title"), "window schema changed");
                }
                else Require(properties.ContainsKey("region"), "screen schema changed");
            }
            Require(tools.Length == 2 && names.SetEquals(new[] { "capture_screen", "capture_window" }),
                "legacy tool list changed");
            var reply = Result(lines[2], 3);
            var content = (object[])reply["content"];
            bool error = reply.ContainsKey("isError") && (bool)reply["isError"];
            Require(content.Length == 1, "unexpected MCP content count");
            var item = (Fields)content[0];
            if (reason == null)
            {
                Require(!error && (string)item["type"] == "image" && (string)item["mimeType"] == "image/png",
                    "expected MCP PNG");
                using (var png = new MemoryStream(Convert.FromBase64String((string)item["data"])))
                    CheckImage(png, color);
            }
            else
            {
                Require(error && (string)item["type"] == "text" && !item.ContainsKey("data") &&
                    ((string)item["text"]).Contains(reason), "expected MCP error without image");
                ObserveDiagnostic("MCP", (string)item["text"]);
            }
            Require(Directory.GetFiles(LegacyProcess.Folder, "*.png").Length == 0, "unexpected MCP output file");
        }

        private static void Test(string label, string title, string reason, Color color)
        {
            foreach (bool mcp in new[] { false, true })
            {
                string name = (mcp ? "MCP " : "CLI ") + label;
                try
                {
                    if (mcp) CheckMcp(title, reason, color);
                    else CheckCli(title, reason, color);
                    Console.WriteLine("PASS " + name + (reason == null ? " PNG + pixels" : " rejected"));
                }
                catch (Exception ex)
                {
                    failures++;
                    Console.WriteLine("FAIL " + name + " " +
                        (ex is InvalidOperationException ? ex.Message : ex.GetType().Name));
                    // Keep the first failure. A second independent invocation on the
                    // unchanged fixture only diagnoses transient missing content.
                    if (ex.Message.StartsWith("missing contrasting pixel marker", StringComparison.Ordinal))
                    {
                        Thread.Sleep(100);
                        try
                        {
                            if (mcp) CheckMcp(title, reason, color);
                            else CheckCli(title, reason, color);
                            Console.WriteLine("NOTE " + name + " unchanged fixture recheck recovered");
                        }
                        catch { Console.WriteLine("NOTE " + name + " unchanged fixture recheck failed"); }
                    }
                }
            }
        }

        private static void Occluded(Sample primary, Sample cover)
        {
            Require(primary.Visible && cover.Visible && primary.Bounds == cover.Bounds, "fixture geometry");
            IntPtr above = primary.Handle;
            for (int i = 0; i < 32 && above != IntPtr.Zero; i++)
            {
                above = GetWindow(above, 3);
                if (above == cover.Handle) return;
            }
            throw new InvalidOperationException("cover not above target");
        }

        private static void SyntheticRetry()
        {
            int calls = 0, verified = 0;
            bool solid;
            Func<Bitmap> source = delegate
            {
                var surface = new Bitmap(240, 140, PixelFormat.Format32bppRgb);
                using (var g = Graphics.FromImage(surface)) g.Clear(Red);
                if (++calls == 2) surface.SetPixel(233, 139, Color.White);
                return surface;
            };
            using (var result = QuickCapture.WindowPixels.ReadVerified(source, () => verified++, out solid))
            {
                Require(result != null && solid && calls == 2 && verified == 4 && result.GetPixel(233, 139).ToArgb() == Color.White.ToArgb(),
                    "incomplete first frame or sparse marker");
            }
            bool cancelled = false;
            calls = verified = 0;
            try
            {
                using (var result = QuickCapture.WindowPixels.ReadVerified(source, delegate
                {
                    if (++verified == 3) throw new OperationCanceledException();
                }, out solid)) { }
            }
            catch (OperationCanceledException) { cancelled = true; }
            Require(cancelled && calls == 1, "captured after target invalidation");
            Console.WriteLine("PASS pixel sequence, sparse content and target recheck before retry");
        }

        private static void Scenarios(Sample primary, Sample cover)
        {
            SyntheticRetry();
            Test("unique", null, null, Red);
            primary.Invoke(new Action(delegate
            {
                cover.Show();
                Require(SetWindowPos(cover.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x13), "cover placement");
                cover.Refresh();
                Occluded(primary, cover);
                Require(cover.Text == primary.Text, "fixture titles mismatch");
            }));
            Test("same title", Caption, "Multiple windows match", Color.Empty);
            Test("no match", "synthetic missing", "No matching window", Color.Empty);
            primary.Invoke(new Action(delegate { cover.Text = "LC contrasting cover"; Occluded(primary, cover); }));
            Test("covered", "SYNTHETIC primary", null, Red);
            Test("cover", "contrasting cover", null, Cyan);
            primary.Invoke(new Action(delegate { primary.Solid = true; primary.Refresh(); }));
            Test("solid only", Caption, "solid-color", Color.Empty);
            primary.Invoke(new Action(delegate
            {
                Occluded(primary, cover);
                ShowWindow(primary.Handle, 7);
                Require(IsIconic(primary.Handle), "fixture not minimized");
            }));
            Test("minimized", Caption, "window is minimized", Color.Empty);
            primary.Invoke(new Action(delegate { Require(IsIconic(primary.Handle), "target unexpectedly restored"); }));
        }

        private static void Fixture(string name)
        {
            const string prefix = "LC_Legacy_";
            Require(name.StartsWith(prefix, StringComparison.Ordinal) &&
                Guid.ParseExact(name.Substring(prefix.Length), "N") != Guid.Empty, "invalid test desktop");
            LegacyProcess.AssertDesktop(name);
            id = name;
            using (var self = Process.GetCurrentProcess()) process = self.ProcessName;
            SetProcessDpiAwareness(2);
            using (var primary = new Sample(Red))
            using (var cover = new Sample(Cyan))
            {
                primary.Show();
                primary.Refresh();
                Exception issue = null;
                var tests = new Thread(delegate()
                {
                    try { Scenarios(primary, cover); }
                    catch (Exception ex) { issue = ex.GetBaseException(); }
                    finally { primary.BeginInvoke(new Action(Application.ExitThread)); }
                }) { IsBackground = true };
                tests.Start();
                Application.Run();
                tests.Join();
                if (issue != null) throw issue;
                Require(failures == 0, "one or more legacy assertions failed");
            }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                Console.OutputEncoding = new UTF8Encoding(false);
                if (args.Length == 0) LegacyProcess.Supervise();
                else if (args.Length == 2 && args[0] == "--fixture") Fixture(args[1]);
                else return 2;
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex is InvalidOperationException ? ex.Message : ex.GetType().Name);
                return 1;
            }
        }

        [DllImport("shcore.dll")] private static extern int SetProcessDpiAwareness(int awareness);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint flag);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }
}
