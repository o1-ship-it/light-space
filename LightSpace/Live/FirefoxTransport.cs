using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // A single WebDriver BiDi connection to an instance we launched. The control
    // address is read only from its fresh, ACL-protected profile. No port search,
    // profile reuse, privileged browser scope or remote debug address in MCP.
    internal sealed class FirefoxTransport : IDisposable
    {
        private readonly ClientWebSocket socket = new ClientWebSocket();
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private readonly SemaphoreSlim send = new SemaphoreSlim(1, 1);
        private readonly object sync = new object();
        private readonly SafeFileHandle job;
        private readonly string executable, desktop;
        private IntPtr process;
        private int serial, pendingId, closed;
        private TaskCompletionSource<Map> answer;
        private Task receiver;
        private volatile bool broken;
        internal Func<string, bool> PermitRequest;
        internal bool Valid
        {
            get
            {
                if (Volatile.Read(ref closed) != 0 || broken) return false;
                try { PrivateStation.VerifyCurrent(desktop); }
                catch { return false; }
                return socket.State == WebSocketState.Open &&
                    process != IntPtr.Zero && DesktopNative.WaitForSingleObject(process, 0) == 258;
            }
        }

        internal static string Installed
        {
            get
            {
                foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
                {
                    var root = Environment.GetFolderPath(folder);
                    if (String.IsNullOrEmpty(root)) continue;
                    string file = Path.Combine(root, @"Mozilla Firefox\firefox.exe");
                    if (File.Exists(file) && (File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0) return file;
                }
                throw new LiveFailure("missing");
            }
        }

        [DllImport("iphlpapi.dll")]
        private static extern uint GetExtendedTcpTable(IntPtr data, ref int length, bool sort, int family, int kind, uint reserved);

        // Look up the one socket named by this task. Require a loopback-only
        // endpoint owned by a process in our exact, non-inheritable browser job.
        internal bool Owns(int local, int remote, bool service)
        {
            return VerifySocket(local, remote, delegate(int pid)
            {
                bool member;
                if (!IsMember(pid, out member) || !member) return false;
                if (!service) return true;
                using (var owner = Process.GetProcessById(pid))
                    return String.Equals(executable, owner.MainModule.FileName, StringComparison.OrdinalIgnoreCase);
            });
        }

        internal static bool VerifySocket(int local, int remote, Func<int, bool> validate)
        {
            int size = 0;
            if (GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 5, 0) != 122 || size < 4 || size > 16 * 1024 * 1024) return false;
            var table = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(table, ref size, false, 2, 5, 0) != 0) return false;
                int count = Marshal.ReadInt32(table);
                if (count < 0 || count > (size - 4) / 24) return false;
                for (int n = 0, i = 4; n < count; n++, i += 24)
                {
                    if (Marshal.ReadInt32(table, i) != (remote == 0 ? 2 : 5) ||
                        Marshal.ReadInt32(table, i + 4) != 0x0100007f ||
                        (ushort)IPAddress.NetworkToHostOrder(Marshal.ReadInt16(table, i + 8)) != local ||
                        remote != 0 && (Marshal.ReadInt32(table, i + 12) != 0x0100007f ||
                        (ushort)IPAddress.NetworkToHostOrder(Marshal.ReadInt16(table, i + 16)) != remote)) continue;
                    return validate(Marshal.ReadInt32(table, i + 20));
                }
                return false;
            }
            catch { return false; }
            finally { Marshal.FreeHGlobal(table); }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeFileHandle OpenProcess(uint mask, bool inherit, int pid);

        private bool IsMember(int pid, out bool member)
        {
            member = false;
            using (var handle = OpenProcess(0x1000, false, pid))
                return !handle.IsInvalid && LiveCommon.IsProcessInJob(handle.DangerousGetHandle(), job, out member);
        }

        internal FirefoxTransport(string station, string profile, Func<string, bool> permit, bool windowed)
        {
            desktop = station;
            PrivateStation.VerifyCurrent(desktop);
            executable = Installed;
            PermitRequest = permit;
            job = DesktopNative.NewJob(true);
            try
            {
#if WINDOWED_FIREFOX
                // Keep the historical diagnostic build switch.
                windowed = true;
#endif
                string args = "-no-remote -new-instance -wait-for-browser " +
                    (windowed ? "" : "-headless ") + "-profile \"" + profile +
                    "\" -window-size 1152,800 --remote-debugging-port 0 about:blank";
                process = DesktopNative.LaunchChild(job, executable, args, desktop, Path.GetTempPath(), null).process;
                string config = Path.Combine(profile, "WebDriverBiDiServer.json");
                var elapsed = Stopwatch.StartNew();
                int port = 0;
                while (elapsed.ElapsedMilliseconds < 10500 && DesktopNative.WaitForSingleObject(process, 0) == 258)
                {
                    if (File.Exists(config))
                    {
                        try
                        {
                            if (new FileInfo(config).Length > 1024 || (File.GetAttributes(config) & FileAttributes.ReparsePoint) != 0)
                                throw new LiveFailure("port");
                            var data = Wire.Decode(File.ReadAllText(config, Wire.Utf8));
                            if (data != null && Equals(Wire.Field(data, "ws_host"), "127.0.0.1"))
                            {
                                port = AgentProtocol.Number(Wire.Field(data, "ws_port"), 1024, 65535);
                                if (Owns(port, 0, true)) break;
                            }
                        }
                        catch (IOException) { }
                        catch (ArgumentException) { }
                    }
                    Thread.Sleep(35);
                }
                if (port == 0) throw new LiveFailure("launch");
                if (!Owns(port, 0, true)) throw new LiveFailure("port");
                socket.Options.Proxy = null;
                socket.Options.UseDefaultCredentials = false;
                using (var timeout = new CancellationTokenSource(3500))
                    socket.ConnectAsync(new Uri("ws://127.0.0.1:" + port + "/session"), timeout.Token).GetAwaiter().GetResult();
                if (!Owns(port, 0, true)) throw new LiveFailure("port");
                receiver = Task.Run((Func<Task>)Receive);
                var init = Command("session.new", new { capabilities = new { alwaysMatch =
                    new Dictionary<string, object> { { "acceptInsecureCerts", false }, { "unhandledPromptBehavior", "dismiss" } } } }, 7000);
                var capabilities = (Map)init["capabilities"];
                bool owned;
                if (!Equals(capabilities["browserName"], "firefox") || !Equals(capabilities["acceptInsecureCerts"], false) ||
                    !IsMember((int)capabilities["moz:processID"], out owned) || !owned ||
                    !String.Equals(profile, (string)capabilities["moz:profile"], StringComparison.OrdinalIgnoreCase))
                    throw new LiveFailure("port");
                PrivateStation.VerifyCurrent(desktop);
                if (windowed)
                {
                    if (!Equals(Wire.Field(capabilities, "moz:headless"), false)) throw new LiveFailure("launch");
                    RequireBrowserWindow((int)capabilities["moz:processID"]);
                }
            }
            catch { Dispose(); throw; }
        }

        // BiDi provides the page. A window on a noninteractive station need not be
        // visible, and having an HWND does not prove that its content rendered.
        private delegate bool Visitor(IntPtr hwnd, IntPtr data);
        [StructLayout(LayoutKind.Sequential)]
        private struct ClientArea { internal int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(IntPtr desk, Visitor visit, IntPtr data);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out ClientArea bounds);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int length);

        private void RequireBrowserWindow(int pid)
        {
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 5500 && DesktopNative.WaitForSingleObject(process, 0) == 258)
            {
                PrivateStation.VerifyCurrent(desktop);
                IntPtr desk = DesktopNative.GetThreadDesktop(DesktopNative.GetCurrentThreadId());
                // A null desktop would make EnumDesktopWindows use the current input desktop.
                if (desk == IntPtr.Zero) throw new LiveFailure("window");
                bool found = false;
                EnumDesktopWindows(desk, delegate(IntPtr hwnd, IntPtr unused)
                {
                    uint owner;
                    if (DesktopNative.GetWindowThreadProcessId(hwnd, out owner) == 0 || owner != pid) return true;
                    var name = new StringBuilder(100);
                    ClientArea area;
                    found = GetClassName(hwnd, name, name.Capacity) > 0 && name.ToString() == "MozillaWindowClass" &&
                        GetClientRect(hwnd, out area) && area.Right - area.Left >= 640 && area.Bottom - area.Top >= 400;
                    return !found;
                }, IntPtr.Zero);
                bool member;
                if (found && IsMember(pid, out member) && member) return;
                Thread.Sleep(80);
            }
            throw new LiveFailure("window");
        }

        private async Task Send(int id, string method, object body)
        {
            byte[] bytes = Wire.Utf8.GetBytes(Wire.Encode(new { id, method, @params = body }));
            await send.WaitAsync(stop.Token).ConfigureAwait(false);
            try { await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, stop.Token).ConfigureAwait(false); }
            finally { send.Release(); }
        }

        private async Task Receive()
        {
            byte[] buffer = new byte[32768];
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    Map message;
                    using (var body = new MemoryStream())
                    {
                        WebSocketReceiveResult frame;
                        do
                        {
                            frame = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), stop.Token).ConfigureAwait(false);
                            if (frame.MessageType != WebSocketMessageType.Text || body.Length + frame.Count > Wire.MaxReply)
                                throw new IOException();
                            body.Write(buffer, 0, frame.Count);
                        } while (!frame.EndOfMessage);
                        message = Wire.Decode(Wire.Utf8.GetString(body.GetBuffer(), 0, (int)body.Length));
                    }
                    if (Equals(Wire.Field(message, "method"), "network.beforeRequestSent"))
                    {
                        var args = (Map)message["params"];
                        if (Equals(Wire.Field(args, "isBlocked"), true))
                        {
                            var item = (Map)args["request"];
                            bool allowed = PermitRequest((string)item["url"]);
                            await Send(Interlocked.Increment(ref serial), allowed ? "network.continueRequest" : "network.failRequest",
                                new { request = (string)item["request"] }).ConfigureAwait(false);
                        }
                    }
                    else if (Wire.Field(message, "id") is int)
                    {
                        lock (sync)
                        {
                            if (answer != null && (int)message["id"] == pendingId) answer.TrySetResult(message);
                        }
                    }
                }
            }
            catch (Exception)
            {
                broken = true;
                lock (sync) { if (answer != null) answer.TrySetCanceled(); }
            }
        }

        internal Map Command(string method, object body, int milliseconds = 5000)
        {
            if (!Valid) throw new LiveFailure("browser");
            var completion = new TaskCompletionSource<Map>();
            int id = Interlocked.Increment(ref serial);
            lock (sync)
            {
                if (answer != null || broken) throw new LiveFailure("browser");
                pendingId = id;
                answer = completion;
            }
            try
            {
                var timer = Stopwatch.StartNew();
                if (!Send(id, method, body).Wait(milliseconds) ||
                    !completion.Task.Wait((int)Math.Max(1, milliseconds - timer.ElapsedMilliseconds)))
                {
                    broken = true;
                    throw new LiveFailure("timeout");
                }
                var response = completion.Task.Result;
                if (!Equals(response["type"], "success"))
                {
                    throw new LiveFailure(method == "browsingContext.navigate" ? "navigation" :
                        method == "browsingContext.captureScreenshot" ? "pixels" : "browser");
                }
                return (Map)response["result"];
            }
            catch (AggregateException) { broken = true; throw new LiveFailure("browser"); }
            finally { lock (sync) { answer = null; } }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref closed, 1) != 0) return;
            try
            {
                stop.Cancel();
                socket.Abort();
                socket.Dispose();
                if (receiver != null && receiver.Wait(500)) { send.Dispose(); stop.Dispose(); }
            }
            finally
            {
                if (process != IntPtr.Zero) DesktopNative.CloseHandle(process);
                LiveCommon.Stop(job);
            }
        }
    }
}
