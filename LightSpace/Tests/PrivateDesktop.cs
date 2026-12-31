using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace LightSpace
{
    // The test runner creates a new, random non-input desktop for each run. It never
    // activates that desktop or enumerates the user's windows. The child checks its binding
    // before loading any UI test or creating any window.
    internal sealed class PrivateDesktop : IDisposable
    {
        private readonly string name;
        private readonly IntPtr desktop;
        private IntPtr process;
        internal readonly int Id;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Startup
        {
            internal int Size;
            internal string Reserved, Desktop, Title;
            internal uint X, Y, Width, Height, Columns, Rows, Fill, Flags;
            internal short Show, Extra;
            internal IntPtr Buffer, Input, Output, Error;
        }
        [StructLayout(LayoutKind.Sequential)] struct Child
        {
            internal IntPtr Process, Thread;
            internal int Pid, Tid;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcess(string file, StringBuilder args, IntPtr pa, IntPtr ta, bool inherit,
            uint flags, IntPtr environment, string folder, ref Startup start, out Child child);
        [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr process, out int result);
        [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process, int result);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr OpenDesktop(string name, uint flags, bool inherit, uint access);

        internal static string Name(string key)
        {
            Guid id;
            if (!Guid.TryParseExact(key, "N", out id)) throw new ArgumentException();
            return "LightSpace_TestUI_" + id.ToString("N");
        }
        internal static string Output(string key)
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Name(key));
        }

        internal PrivateDesktop(string key, bool create, int scale, bool agent = false, bool lab = false, bool consent=false)
        {
            name = Name(key);
            if (create)
            {
                desktop = DesktopNative.CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x01ff, IntPtr.Zero);
                if (desktop == IntPtr.Zero) throw new Win32Exception();
                DesktopNative.EnsureNonInput(desktop);
            }
            else DesktopNative.VerifyDesktop(name);
            try
            {
                string exe = Application.ExecutablePath;
                var mode = !create ? "--private-fixture" : consent ? "--private-consent" : lab ? "--private-ui-lab" : agent ? "--private-ui-agent" : "--private-ui";
                var args = new StringBuilder("\"" + exe + "\" " + mode + " " + key + " " + scale);
                var settings = new Startup { Size = Marshal.SizeOf(typeof(Startup)), Desktop = @"WinSta0\" + name };
                Child info;
                if (!CreateProcess(exe, args, IntPtr.Zero, IntPtr.Zero, false, 0x08000000, IntPtr.Zero,
                    AppDomain.CurrentDomain.BaseDirectory, ref settings, out info)) throw new Win32Exception();
                DesktopNative.CloseHandle(info.Thread);
                process = info.Process;
                Id = info.Pid;
            }
            catch { Dispose(); throw; }
        }

        private int Wait()
        {
            var elapsed = Stopwatch.StartNew();
            int samples = 0;
            while (true)
            {
                // Check only the surface we created. A user's foreground handle may
                // legitimately change while their input stays off the test desktop.
                DesktopNative.EnsureNonInput(desktop);
                uint current;
                if (DesktopNative.GetWindowThreadProcessId(GetForegroundWindow(),out current)!=0 && current==Id)
                    throw new InvalidOperationException("Test manager became foreground");
                samples++;
                uint wait = DesktopNative.WaitForSingleObject(process, 75);
                if (wait == 0) break;
                if (wait != 258 || elapsed.ElapsedMilliseconds > 120000) throw new TimeoutException("Private UI timed out");
            }
            DesktopNative.EnsureNonInput(desktop);
            Console.WriteLine("PASS: private desktop non-input, no foreground manager at all " + (samples + 1) + " samples");
            int status;
            if (!GetExitCodeProcess(process, out status)) throw new Win32Exception();
            return status;
        }

        internal static int Run(string[] args)
        {
            if (args.Length == 2 && (args[0] == "--ui" || args[0] == "--ui-agent" || args[0] == "--ui-lab" || args[0]=="--ui-consent"))
            {
                int scale = Int32.Parse(args[1]);
                if (scale != 100 && scale != 125 && scale != 150 && scale != 200) throw new ArgumentException();
                var before = GetForegroundWindow();
                string key = Guid.NewGuid().ToString("N");
                string folder = Output(key);
                Directory.CreateDirectory(folder);
                int result;
                using (var host = new PrivateDesktop(key, true, scale, args[0] == "--ui-agent", args[0] == "--ui-lab",args[0]=="--ui-consent")) result = host.Wait();
                string log = Path.Combine(folder, "report.txt");
                if (File.Exists(log)) Console.WriteLine(File.ReadAllText(log, Encoding.UTF8));
                else result = 1;
                Console.WriteLine("UI test artifacts: " + folder);
                Console.WriteLine("Foreground handle unchanged: " + (GetForegroundWindow() == before));
                var deadline = Stopwatch.StartNew();
                for (;;)
                {
                    var desktop = OpenDesktop(Name(key), 0, false, 0x0040);
                    int error = Marshal.GetLastWin32Error();
                    if (desktop == IntPtr.Zero)
                    {
                        if (error != 2) throw new Win32Exception(error, "Cannot verify desktop destruction");
                        Console.WriteLine("PASS: test desktop destroyed, wait " + deadline.ElapsedMilliseconds + " ms");
                        break;
                    }
                    DesktopNative.CloseDesktop(desktop);
                    if (deadline.ElapsedMilliseconds >= 3000) throw new InvalidOperationException("Private desktop still in use");
                    System.Threading.Thread.Sleep(30);
                }
                return result;
            }
            if (args.Length != 3) return 1;
            DesktopNative.VerifyDesktop(Name(args[1]));
            int dpi = Int32.Parse(args[2]);
            if (dpi != 100 && dpi != 125 && dpi != 150 && dpi != 200) return 1;
            if (args[0] == "--private-fixture") return UITests.Fixture(args[1]);
            if (args[0] != "--private-ui" && args[0] != "--private-ui-agent" && args[0] != "--private-ui-lab" && args[0]!="--private-consent") return 1;
            using (var log = new StreamWriter(Path.Combine(Output(args[1]), "report.txt"), false, Encoding.UTF8))
            {
                log.AutoFlush = true;
                try {
                    if (args[0]=="--private-consent") return PermissionTests.ApprovalDisplay(args[1],dpi,log);
                    return UITests.Run(args[1], dpi, log, args[0] == "--private-ui-agent", args[0] == "--private-ui-lab"); }
                catch (Exception ex) { log.WriteLine(ex); return 1; }
            }
        }

        public void Dispose()
        {
            if (process != IntPtr.Zero)
            {
                if (DesktopNative.WaitForSingleObject(process, 0) != 0)
                {
                    TerminateProcess(process, 1);
                    DesktopNative.WaitForSingleObject(process, 5000);
                }
                DesktopNative.CloseHandle(process);
                process = IntPtr.Zero;
            }
            if (desktop != IntPtr.Zero) DesktopNative.CloseDesktop(desktop);
        }
    }
}
