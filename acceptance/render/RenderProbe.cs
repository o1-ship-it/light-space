// Linked only in the opt-in synthetic build assembled by pair.py.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal sealed partial class AgentProcess
    {
        [DllImport("kernel32.dll", EntryPoint="SetInformationJobObject", SetLastError=true)]
        private static extern bool SetUi(SafeFileHandle job, int kind, ref uint ui, int size);
        [DllImport("kernel32.dll", EntryPoint="QueryInformationJobObject", SetLastError=true)]
        private static extern bool CheckUi(SafeFileHandle job, int kind, out uint ui, int size, IntPtr used);
        [DllImport("kernel32.dll", EntryPoint="DuplicateHandle", SetLastError=true)]
        private static extern bool Copy(IntPtr from, IntPtr source, SafeFileHandle to,
            out IntPtr result, uint rights, bool inherit, uint options);

        private void RestrictFixture()
        {
            job = CreateJobObject(IntPtr.Zero, null);
            Require(!job.IsInvalid);
            var limits = new Limits { Flags = 0x2000 | 8, MaxActive = 1 };
            Require(SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(typeof(Limits))));
            uint ui = 255;
            Require(SetUi(job, 4, ref ui, sizeof(uint)));
        }

        [DllImport("user32.dll", SetLastError=true)]
        private static extern bool UserHandleGrantAccess(IntPtr hwnd, SafeFileHandle job, bool access);

        internal void GrantMarker(IntPtr handle, bool grant)
        {
            Require(UserHandleGrantAccess(handle,job,grant));
        }

        internal int GiveFixtureHandle(IntPtr obj)
        {
            uint flags;
            bool member;
            IntPtr value;
            Require(obj != IntPtr.Zero && enrolled && Alive && IsProcessInJob(process, job, out member) && member);
            Require(Count == 1 && CheckUi(job, 4, out flags, sizeof(uint), IntPtr.Zero) && flags == 255);
            Require(Copy(GetCurrentProcess(), obj, process, out value, 0, false, 2));
            return value.ToInt32();
        }
    }

    internal sealed partial class AgentChannel
    {
        [DllImport("kernel32.dll", SetLastError=true)] private static extern bool DuplicateHandle(
            IntPtr proc, IntPtr handle, IntPtr dest, out IntPtr copy, uint access, bool inherit, int options);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("user32.dll",SetLastError=true)] private static extern bool SetThreadDesktop(IntPtr desk);

        internal Map GrantMarker(IntPtr desk, string label, int hwnd, uint pid, bool grant)
        {
            Exception problem = null;
            Map control = null;
            IntPtr copy;
            if (!DuplicateHandle(GetCurrentProcess(),desk,GetCurrentProcess(),out copy,0,false,2))
                throw new Win32Exception();
            var verifier = new Thread(delegate() {
                try
                {
                    if (!SetThreadDesktop(copy)) throw new Win32Exception();
                    DesktopNative.VerifyDesktop(label);
                    CheckedGrant(hwnd, pid, grant);
#if GRAPHICS_CAPTURE
                    // Separate same-login reference on the same synthetic HWND.
                    // Never returned to a worker or used as its capture fallback.
                    control = Marker.GraphicsSample(new IntPtr(hwnd),pid,label,grant ? 0 : 1);
#endif
                }
                catch (Exception ex) { problem = ex; }
            });
            verifier.SetApartmentState(ApartmentState.MTA);
            verifier.IsBackground = true;
            verifier.Start();
            if (!verifier.Join(6000)) throw new TimeoutException();
            if (!DesktopNative.CloseDesktop(copy))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Verifier handle not released");
            if (problem != null) throw problem;
            return control;
        }

        private void CheckedGrant(int hwnd, uint pid, bool grant)
        {
            uint actual;
            var handle = new IntPtr(hwnd);
            if (DesktopNative.GetWindowThreadProcessId(handle, out actual) == 0 || actual != pid)
                throw new InvalidDataException("Marker owner mismatch");
            worker.GrantMarker(handle,grant);
        }
        internal Stream FixturePipe { get { return pipe; } }
        internal uint FixturePid { get { return worker.Pid; } }

        internal void StartFixture(IntPtr sta, IntPtr desk, string label, uint target)
        {
            if (!IsValid) throw new InvalidOperationException();
            Wire.Write(pipe, Wire.Encode(new Map {
                {"station",worker.GiveFixtureHandle(sta)}, {"desktop",worker.GiveFixtureHandle(desk)},
                {"label",label}, {"target",checked((int)target)}
            }), 512);
        }
    }

    internal static class RenderProbe
    {
        [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern IntPtr OpenWindowStation(string name, bool inherit, int mask);
        [DllImport("user32.dll",SetLastError=true)]
        private static extern bool CloseWindowStation(IntPtr handle);
        [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern IntPtr OpenDesktop(string name, uint flags, bool inherit, uint rights);
        [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern bool GetUserObjectInformation(IntPtr h, int kind, StringBuilder b, int cap, out int used);
        [DllImport("user32.dll",SetLastError=true)] private static extern bool SetProcessWindowStation(IntPtr sta);
        [DllImport("user32.dll",SetLastError=true)] private static extern bool SetThreadDesktop(IntPtr desk);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("kernel32.dll",SetLastError=true)] private static extern bool GetHandleInformation(IntPtr h, out uint flags);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool QueryInformationJobObject(IntPtr job, int kind, out uint flags, int size, IntPtr used);

        private static void VerifyLabel(IntPtr h, string label)
        {
            int bytes;
            uint flags;
            var name = new StringBuilder(160);
            if (!GetUserObjectInformation(h, 2, name, name.Capacity * 2, out bytes) || name.ToString() != label ||
                !GetHandleInformation(h, out flags) || (flags & 1) != 0)
                throw new InvalidOperationException("Unverified or inheritable handle");
        }

        // AgentProgram has already authenticated the manager and checked SID, job,
        // work tree and startup station. This is its only command handler in the lab.
        internal static void Worker(Stream pipe, string original)
        {
            PrivateStation.VerifyCurrent(original);
            var request = Wire.Decode(Wire.Read(pipe, 512));
            uint flags;
            using (var identity = WindowsIdentity.GetCurrent())
                if (!String.Equals(Environment.UserName, AgentIdentity.Name, StringComparison.OrdinalIgnoreCase) ||
                    new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator) ||
                    !QueryInformationJobObject(IntPtr.Zero, 4, out flags, 4, IntPtr.Zero) || flags != 255)
                    throw new InvalidOperationException("Unexpected worker or job");
            AgentProtocol.Keys(request, "station", "desktop", "label", "target");
            var station = new IntPtr((int)request["station"]);
            var desktop = new IntPtr((int)request["desktop"]);
            var label = (string)request["label"];
            if (!Regex.IsMatch(label, @"\ALightSpace_[0-9a-f]{32}\z")) throw new InvalidDataException();
            VerifyLabel(station, "WinSta0");
            VerifyLabel(desktop, label);
            DesktopNative.EnsureNonInput(desktop);
            if (!SetProcessWindowStation(station) || !SetThreadDesktop(desktop)) throw new Win32Exception();
            DesktopNative.VerifyDesktop(label);
            if (DesktopNative.LocalDesktopPath(label) != @"WinSta0\" + label) throw new InvalidOperationException();
            uint target = checked((uint)(int)request["target"]);
            if (target == 0) Marker.Draw(pipe, label);
            else Marker.Read(pipe, label, target);
            DesktopNative.EnsureNonInput(desktop);
            Wire.Write(pipe, "finished", 32);
        }

        private static bool Retired(string label)
        {
            for (int i = 0; i < 30; i++)
            {
                var desk = OpenDesktop(label, 0, false, 1);
                if (desk == IntPtr.Zero)
                {
                    int code = Marshal.GetLastWin32Error();
                    if (code != 2 && code != 1168) Console.WriteLine("Unexpected retirement code " + code);
                    return code == 2 || code == 1168;
                }
                if (!DesktopNative.CloseDesktop(desk)) return false;
                Thread.Sleep(40);
            }
            return false;
        }

        private static void Trial(string label, int drawMask, int readMask)
        {
            var account = AgentIdentity.Load();
            if (DesktopNative.LocalDesktopPath(label) != @"WinSta0\" + label) throw new InvalidOperationException();
            var desk = ApplicationChannel.NewDesktop(label, account.Sid.Value, false);
            IntPtr drawing = IntPtr.Zero, reading = IntPtr.Zero;
            try
            {
                DesktopNative.EnsureNonInput(desk);
                drawing = OpenWindowStation("WinSta0", false, drawMask);
                reading = OpenWindowStation("WinSta0", false, readMask);
                if (drawing == IntPtr.Zero || reading == IntPtr.Zero) throw new Win32Exception();
                using (var actor = new AgentChannel(CancellationToken.None))
                using (var viewer = new AgentChannel(CancellationToken.None))
                using (var timeout = new Timer(delegate { actor.Interrupt(); viewer.Interrupt(); }, null, 16000, Timeout.Infinite))
                {
                    int samples = 0, focus = 0;
                    using (var guard = new Timer(delegate {
                        uint pid;
                        if (DesktopNative.GetWindowThreadProcessId(GetForegroundWindow(), out pid) != 0 &&
                            (pid == actor.FixturePid || pid == viewer.FixturePid))
                            Interlocked.Exchange(ref focus, 1);
                        Interlocked.Increment(ref samples);
                    }, null, 0, 10))
                    {
                        if (actor.FixturePid == viewer.FixturePid) throw new InvalidOperationException();
                        actor.StartFixture(drawing, desk, label, 0);
                        viewer.StartFixture(reading, desk, label, actor.FixturePid);
                        var source = actor.FixturePipe;
                        var sink = viewer.FixturePipe;
                        for (int frame = 0; frame < 2; frame++)
                        {
                            DesktopNative.EnsureNonInput(desk);
                            var row = Wire.Decode(Wire.Read(source, 2048));
                            int hwnd = (int)row["hwnd"];
                            if (hwnd == 0 || (int)row["frame"] != frame ||
                                !Equals(row["control"],true)) throw new InvalidDataException("No marker control");
                            row.Remove("hwnd");
                            Map reference = null;
                            if (frame==0) reference=viewer.GrantMarker(desk,label,hwnd,actor.FixturePid,true);
                            Wire.Write(sink, hwnd.ToString(System.Globalization.CultureInfo.InvariantCulture), 32);
                            var observation = Wire.Decode(Wire.Read(sink, 2048));
                            if (frame==1) reference=viewer.GrantMarker(desk,label,hwnd,actor.FixturePid,false);
                            if (reference!=null) observation["operator_control"]=reference;
                            Console.WriteLine(Wire.Encode(new Map {
                                {"target",drawMask}, {"reader",readMask}, {"source",row}, {"observed",observation}
                            }));
                            if (Volatile.Read(ref focus) != 0) throw new InvalidOperationException("Foreground violation");

                            Wire.Write(source, frame == 0 ? "change" : "finish", 32);
                        }
                        if (Wire.Read(sink, 32) != "finished" || Wire.Read(source, 32) != "finished")
                            throw new InvalidDataException("Missing worker acknowledgment");
                        DesktopNative.EnsureNonInput(desk);
                    }
                    Console.WriteLine("Foreground samples={0} violations={1}", samples, focus);
                    if (samples == 0 || focus != 0) throw new InvalidOperationException("Foreground");
                }
            }
            finally
            {
                bool a = drawing == IntPtr.Zero || CloseWindowStation(drawing);
                bool b = reading == IntPtr.Zero || CloseWindowStation(reading);
                bool c = DesktopNative.CloseDesktop(desk);
                bool gone = Retired(label);
                Console.WriteLine("Handles closed={0} desktop retired={1}", a && b && c, gone);
                if (!a || !b || !c || !gone) throw new InvalidOperationException("Cannot confirm cleanup");
            }
        }

        internal static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            if (args.Length != 1 || args[0] != "--authorized-synthetic-pair") return 2;
            try
            {
                // Same executable, actor and reader login flow, job, drawing and
                // geometry. Change only WINSTA_READSCREEN independently at each end.
                foreach (int pair in new[] {0,1,3,2,2,3,1,0})
                {
                    int target = 2 | ((pair & 2) << 8);
                    int reader = 2 | ((pair & 1) << 9);
                    Console.WriteLine("Pair target={0:X} reader={1:X}",target,reader);
                    Trial("LightSpace_" + Guid.NewGuid().ToString("N"), target, reader);
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Aborted " + ex.GetType().Name + " " + ex.Message);
                Console.Error.WriteLine(ex.InnerException == null ? ex.StackTrace : ex.InnerException.StackTrace);
                return 1;
            }
        }
    }
}
