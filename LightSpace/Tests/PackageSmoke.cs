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
                    Check(tools.Length == 35, "Packaged MCP catalog mismatch");
                    Func<string,Map> schema=toolKey=>(Map)((Map)tools.Cast<Map>().Single(tool =>
                        Equals(tool["name"],toolKey))["inputSchema"])["properties"];
                    Check(Equals(((Map)schema("capture_app_overview")["offset"])["maximum"],31) &&
                        Equals(((Map)schema("inspect_controls")["offset"])["maximum"],500000) &&
                        ((object[])((Map)schema("app_pointer")["gesture"])["enum"]).Length==10 &&
                        ((object[])((Map)schema("app_pointer")["gesture"])["enum"]).Contains("drag_across") &&
                        ((object[])((Map)schema("capture_app_overview")["layout"])["enum"]).Contains("desktop"),
                        "Incorrect offset or gesture schema");
                    var access = tools.Cast<Map>().Single(tool => Equals(tool["name"], "request_access"));
                    var fields = (Map)((Map)access["inputSchema"])["properties"];
                    Check(fields.Count == 13 && fields.ContainsKey("network_scope") && fields.ContainsKey("browser_engine") && fields.ContainsKey("execution_mode") && fields.ContainsKey("workspace_id") && fields.ContainsKey("start_url") && fields.ContainsKey("app_name") && fields.ContainsKey("prepare") && fields.ContainsKey("require_agent"), "Packaged account constraint missing");
                    Check(Equals(((Map)schema("capture_workspace")["canvas_only"])["type"],"boolean") &&
                        Equals(((Map)schema("submit_program")["saved"])["type"],"boolean") &&
                        ((object[])((Map)fields["browser_engine"])["enum"]).Contains("firefox_windowed"),
                        "Packaged drawing, saved-program or windowed browser options missing");
                    var press=schema("press_app_control");
                    Check(press.Count==2 && press.ContainsKey("workspace_id") && press.ContainsKey("control_id") &&
                        ((object[])((Map)fields["browser_engine"])["enum"]).Contains("chromium_shell") &&
                        ((object[])((Map)((Map)fields["permissions"])["items"])["enum"]).Contains("press"),
                        "Packaged optional engine or control permission missing");
                    var ask = client.Raw("request_access", new { });
                    Check(Equals(Wire.Field(ask, "isError"), true) &&
                        ((string)((Map)((object[])ask["content"])[0])["text"]).StartsWith("no_task "), "Expected idle manager to reject task access");
                    Console.WriteLine("PASS production manager + connector in extracted package, 35 tools, no implicit access");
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

        private static int ColdClient(string name)
        {
            Guid tag;
            const string prefix="LightSpace_Chat_";
            Check(name.StartsWith(prefix,StringComparison.Ordinal) &&
                Guid.TryParseExact(name.Substring(prefix.Length),"N",out tag),"Unexpected test desktop");
            DesktopNative.VerifyDesktop(name);
            uint pid=0;
            using (var client=new Client())
            {
                var web=client.Tool("request_access",new { mode="browser",purpose="检查书目",duration_minutes=3,
                    permissions=new[]{"read"},prepare=true,require_agent=true });
                var request=client.Tool("request_access",new { mode="application",purpose="检查后台控件",duration_minutes=2,
                    permissions=new[]{"read"},prepare=true,require_agent=true });
                Check(Equals(request["state"],"pending") && Equals(request["needs_setup"],true) &&
                    !request.ContainsKey("workspace_id") && Equals(request["mode"],"application"),"Missing setup barrier");
                Check(Equals(web["state"],"pending") && Equals(web["needs_setup"],true) &&
                    !web.ContainsKey("workspace_id") && Equals(web["mode"],"browser") &&
                    !Equals(web["code"],request["code"]),"Missing browser setup or duplicate code");
                Check(((object[])client.Tool("list_workspaces",new{})["workspaces"]).Length==0,"Unapproved tasks");
                var desktop=DesktopNative.GetThreadDesktop(DesktopNative.GetCurrentThreadId());
                bool visible=false;
                EnumDesktopWindows(desktop,delegate(IntPtr hwnd, IntPtr unused) {
                    var title=new StringBuilder(100);
                    GetWindowText(hwnd,title,title.Capacity);
                    if (title.ToString()=="轻境  ·  LightSpace")
                    {
                        DesktopNative.GetWindowThreadProcessId(hwnd,out pid);
                        visible=IsWindowVisible(hwnd);
                        return false;
                    }
                    return true;
                },IntPtr.Zero);
                Check(pid!=0 && !visible,"Incorrect cold launch desktop or visible manager");
            }
            using(var proc=Process.GetProcessById((int)pid))
            {
                // Keep a handle while the process is alive. It was launched by MCP.
                IntPtr handle=proc.Handle;
                int code;
                Check(proc.WaitForExit(24000) && GetExitCodeProcess(handle,out code) && code==0,
                    "Abandoned approval manager left running");
            }
            return 0;
        }

        private static void VerifyCold()
        {
            string name="LightSpace_Chat_"+Guid.NewGuid().ToString("N");
            IntPtr desktop=DesktopNative.CreateDesktop(name,IntPtr.Zero,IntPtr.Zero,0,0x01ff,IntPtr.Zero);
            Check(desktop!=IntPtr.Zero,"Cannot create isolated client desktop");
            try
            {
                DesktopNative.EnsureNonInput(desktop);
                using(var job=DesktopNative.NewJob(false,true))
                {
                    var helper=DesktopNative.LaunchChild(job, Path.Combine(root,"PackageSmoke.exe"),
                        "--cold "+name, DesktopNative.LocalDesktopPath(name),root,null);
                    try
                    {
                        int code;
                        Check(DesktopNative.WaitForSingleObject(helper.process,39000)==0 &&
                            GetExitCodeProcess(helper.process,out code) && code==0,"Chat-first startup or cleanup failed");
                    }
                    finally { DesktopNative.CloseHandle(helper.process); }
                }
            }
            finally { DesktopNative.CloseDesktop(desktop); }
            Console.WriteLine("PASS cold MCP: private desktop, hidden manager, two pending codes, no implicit grants and idle exit");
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
                Check(browser.Evaluate("document.querySelector('textarea').value.includes('require_agent=true') ? 'yes' : 'no'")=="yes",
                    "Guide is missing ready-to-send instructions");
                Check(state == "39", "Guide image rendering: " + state);
                Check(browser.Evaluate("typeof display") == "function", "Offline guide script not initialized");
                foreach (int width in new[] { 1152, 390 })
                {
                    browser.Call("Emulation.setDeviceMetricsOverride", new { width, height = 800, deviceScaleFactor = 1, mobile = false });
                    string status = browser.Evaluate(@"(()=>{if(sections.length!==39||checks.length!==39)return 'missing';for(let i=0;i<39;i++){
                        display(i);if(buttons[i].hidden||!buttons[i].offsetWidth||!nav.some(b=>b.getAttribute('aria-pressed')==='true')||
                        document.querySelectorAll('section:not([hidden])').length!==1 ||
                        document.documentElement.scrollWidth>innerWidth || sections[i].querySelector('img').naturalWidth<600 ||
                        sections[i].querySelector('img').naturalHeight<400)return 'layout '+i;}
                        display(0);
                        const example=sections[0].querySelector('textarea');
                        if(!example || example.scrollHeight>example.clientHeight+2)return 'prompt clipping';
                        checks[0].checked=true;update();if(byId('meter').value!==1)return 'progress';
                        checks.forEach(c=>c.checked=true);update();if(byId('meter').value!==39||byId('meter').max!==39)return 'total';
                        checks.forEach(c=>c.checked=false);update();display(0);window.scrollTo(0,0);return 'ok';})()");
                    Check(status == "ok", "Offline guide " + status + " at width " + width);
                    var picture = browser.Call("Page.captureScreenshot", new { format = "png", fromSurface = true });
                    File.WriteAllBytes(Path.Combine(output, "guide-" + width + ".png"), Convert.FromBase64String((string)picture["data"]));
                }
            }
            Console.WriteLine("PASS offline guide rendered at 1152px and 390px, all 39 pages and progress");
        }

        private static int Main(string[] args)
        {
            try
            {
                root = AppDomain.CurrentDomain.BaseDirectory;
                if(args.Length==2 && args[0]=="--cold") return ColdClient(args[1]);
                VerifyManager();
                VerifyCold();
                VerifyGuide(args[0]);
                return 0;
            }
            catch (Exception ex)
            {
                if (args.Length==2 && args[0]=="--cold")
                    File.WriteAllText(Path.Combine(root,@"..\..\LightSpace.package-guide\cold.txt"),ex.ToString());
                else Console.Error.WriteLine(ex);
                return 1;
            }
        }
    }
}
