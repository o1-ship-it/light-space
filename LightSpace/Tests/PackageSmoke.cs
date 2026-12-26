using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // Launch the extracted production executable with an explicit desktop. The close
    // request is sent only to that PID on that desktop, with no input synthesis.
    internal static class PackageSmoke
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Startup
        {
            internal int Size;
            internal string Reserved, Desktop, Title;
            internal uint X, Y, Width, Height, Columns, Rows, Fill, Flags;
            internal short Show, Extra;
            internal IntPtr Buffer, Input, Output, Error;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Child { internal IntPtr Handle, Thread; internal uint Id, ThreadId; }
        private delegate bool Visitor(IntPtr hwnd, IntPtr data);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(string name, StringBuilder args, IntPtr pa, IntPtr ta, bool inherit,
            uint flags, IntPtr environment, string folder, ref Startup settings, out Child child);
        [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr process, out int status);
        [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr process, int code);
        [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(IntPtr desktop, Visitor visit, IntPtr data);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder value, int size);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wp, IntPtr lp);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr OpenDesktop(string name, uint flags, bool inherit, uint access);

        private static string root;
        private static void Check(bool test, string error) { if (!test) throw new Exception(error); }

        private static IntPtr FindForm(IntPtr desktop, uint expected)
        {
            DesktopNative.EnsureNonInput(desktop);
            IntPtr found = IntPtr.Zero;
            EnumDesktopWindows(desktop, delegate(IntPtr hwnd, IntPtr unused)
            {
                uint pid;
                DesktopNative.GetWindowThreadProcessId(hwnd, out pid);
                if (pid != expected || !IsWindowVisible(hwnd)) return true;
                var value = new StringBuilder(100);
                GetWindowText(hwnd, value, value.Capacity);
                if (value.ToString() != "轻境  ·  LightSpace") return true;
                found = hwnd;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        private static void VerifyManager()
        {
            string name = "LightSpace_Pack_" + Guid.NewGuid().ToString("N");
            IntPtr desktop = DesktopNative.CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x01ff, IntPtr.Zero);
            Check(desktop != IntPtr.Zero, "Cannot create package test desktop");
            Child child = new Child();
            try
            {
                DesktopNative.EnsureNonInput(desktop);
                var start = new Startup { Size = Marshal.SizeOf(typeof(Startup)), Desktop = @"WinSta0\" + name };
                string exe = Path.Combine(root, "轻境.exe");
                if (!CreateProcess(exe, new StringBuilder("\"" + exe + "\""), IntPtr.Zero, IntPtr.Zero, false,
                        0x08000000, IntPtr.Zero, root, ref start, out child)) throw new Win32Exception();
                DesktopNative.CloseHandle(child.Thread);
                IntPtr form = IntPtr.Zero;
                var timer = Stopwatch.StartNew();
                while ((form = FindForm(desktop, child.Id)) == IntPtr.Zero && timer.ElapsedMilliseconds < 9000)
                {
                    Check(DesktopNative.WaitForSingleObject(child.Handle, 25) == 258, "Manager exited before showing its home screen");
                }
                Check(form != IntPtr.Zero, "Home screen not found on the package desktop");
                using (var proc = Process.GetProcessById((int)child.Id))
                using (var client = new Client())
                {
                    var tools = (object[])client.Call("tools/list", new { })["tools"];
                    Check(tools.Length == 22, "Packaged MCP catalog mismatch");
                    var access = tools.Cast<Map>().Single(tool => Equals(tool["name"], "request_access"));
                    var fields = (Map)((Map)access["inputSchema"])["properties"];
                    Check(fields.Count == 6 && fields.ContainsKey("require_agent"), "Packaged account constraint missing");
                    var ask = client.Raw("request_access", new { });
                    Check(Equals(Wire.Field(ask, "isError"), true) &&
                        ((string)((Map)((object[])ask["content"])[0])["text"]).StartsWith("no_task "), "Expected idle manager to reject task access");
                    Console.WriteLine("PASS production manager + connector in extracted package, 22 tools, no implicit access");
                    Console.WriteLine("Production idle WS {0:F1} MiB / private {1:F1} MiB", proc.WorkingSet64 / 1048576d, proc.PrivateMemorySize64 / 1048576d);
                }
                Check(FindForm(desktop, child.Id) == form && PostMessage(form, 16, IntPtr.Zero, IntPtr.Zero), "No manager to close");
                int status;
                Check(DesktopNative.WaitForSingleObject(child.Handle, 10000) == 0 &&
                    GetExitCodeProcess(child.Handle, out status) && status == 0, "Production shutdown");
            }
            finally
            {
                if (child.Handle != IntPtr.Zero)
                {
                    if (DesktopNative.WaitForSingleObject(child.Handle, 0) == 258)
                    {
                        TerminateProcess(child.Handle, 1);
                        DesktopNative.WaitForSingleObject(child.Handle, 5000);
                    }
                    DesktopNative.CloseHandle(child.Handle);
                }
                DesktopNative.CloseDesktop(desktop);
            }
            Check(SpinWait.SpinUntil(delegate
            {
                IntPtr retry = OpenDesktop(name, 0, false, 0x0040);
                if (retry == IntPtr.Zero) return Marshal.GetLastWin32Error() == 2;
                DesktopNative.CloseDesktop(retry);
                return false;
            }, 3000), "Package test desktop not released");
            Console.WriteLine("PASS production shutdown and non-input desktop cleanup");
        }

        private static void VerifyGuide(string output)
        {
            string html = File.ReadAllText(Path.Combine(root, "Guide.html"), Encoding.UTF8);
            foreach (string path in Directory.GetFiles(Path.Combine(root, "Preview"), "*.png"))
            {
                string url = "src=\"Preview/" + Path.GetFileName(path) + "\"";
                Check(html.Contains(url), "Preview reference missing");
                html = html.Replace(url, "src=\"data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(path)) + "\"");
            }
            using (var browser = new BrowserProtocol())
            {
                // BrowserProtocol normally blocks every subresource. The guide fixture
                // uses inline data: images. Keep file and network protocols blocked.
                browser.Call("Network.setBlockedURLs", new { urls = new[] { "http://*", "https://*", "file://*", "ftp://*", "ws://*", "wss://*" } });
                string data = new JavaScriptSerializer { MaxJsonLength = 4000000 }.Serialize(html);
                browser.Evaluate("document.open();document.write(" + data + ");document.close();'ok'");
                string state = browser.Evaluate("Promise.all(Array.from(document.images).map(i=>i.decode())).then(()=>String(document.images.length)).catch(e=>String(e))");
                Check(state == "15", "Guide image rendering: " + state);
                Check(browser.Evaluate("typeof display") == "function", "Offline guide script not initialized");
                foreach (int width in new[] { 1152, 390 })
                {
                    browser.Call("Emulation.setDeviceMetricsOverride", new { width, height = 800, deviceScaleFactor = 1, mobile = false });
                    string status = browser.Evaluate(@"(()=>{if(sections.length!==15||checks.length!==15)return 'missing';for(let i=0;i<15;i++){
                        display(i);if(document.querySelectorAll('section:not([hidden])').length!==1 ||
                        document.documentElement.scrollWidth>innerWidth || sections[i].querySelector('img').naturalWidth<600 ||
                        sections[i].querySelector('img').naturalHeight<450)return 'layout '+i;}
                        checks[0].checked=true;update();if(byId('meter').value!==1)return 'progress';
                        checks.forEach(c=>c.checked=true);update();if(byId('meter').value!==15||byId('meter').max!==15)return 'total';
                        checks.forEach(c=>c.checked=false);update();display(0);window.scrollTo(0,0);return 'ok';})()");
                    Check(status == "ok", "Offline guide " + status + " at width " + width);
                    var picture = browser.Call("Page.captureScreenshot", new { format = "png", fromSurface = true });
                    File.WriteAllBytes(Path.Combine(output, "guide-" + width + ".png"), Convert.FromBase64String((string)picture["data"]));
                }
            }
            Console.WriteLine("PASS offline guide rendered at 1152px and 390px, all 15 pages and progress");
        }

        private static int Main(string[] args)
        {
            try
            {
                root = AppDomain.CurrentDomain.BaseDirectory;
                VerifyManager();
                VerifyGuide(args[0]);
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}
