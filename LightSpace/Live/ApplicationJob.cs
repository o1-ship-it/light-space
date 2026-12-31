using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // One operator selection per authenticated channel. Neither a path, program
    // arguments nor a process identifier is accepted from an MCP request.
    internal sealed class ApplicationJob : IDisposable
    {
        private readonly SafeFileHandle job;
        private readonly SecurityIdentifier user;
        private readonly string desktop;
        private int closed;
        internal readonly bool Local, DrawForms, QtWidgets;
        internal readonly int WidgetMajor;
        internal readonly uint PrimaryPid;
        internal readonly CodeDocument Editor;
        private readonly uint self = DesktopNative.GetCurrentProcessId();

        internal ApplicationJob(string name, uint primaryPid)
        {
            PrimaryPid = primaryPid;
            desktop = name;
            Local = true;
            VerifyDesktop();
            using (var id = WindowsIdentity.GetCurrent())
            {
                if (new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator)) throw new LiveFailure("scope");
                user = id.User;
            }
            if (!LocalMember(self)) throw new LiveFailure("scope");
        }

        // The helper queries its immediate UI-restricted job. All job handles
        // stay with the manager, so a crash still triggers kill-on-last-close.
        [DllImport("kernel32.dll")] private static extern bool QueryInformationJobObject(
            IntPtr job, int type, [Out] byte[] data, int length, out int written);
        private static bool LocalMember(uint pid)
        {
            byte[] buffer = new byte[8 + IntPtr.Size * 24];
            int length;
            if (!QueryInformationJobObject(IntPtr.Zero,3,buffer,buffer.Length,out length)) return false;
            int n = BitConverter.ToInt32(buffer,4);
            if (n < 1 || n > 24 || length < 8 + n * IntPtr.Size || n != BitConverter.ToInt32(buffer,0)) return false;
            for (int i = 0; i < n; i++)
                if (BitConverter.ToUInt32(buffer,8+i*IntPtr.Size) == pid) return true;
            return false;
        }

        internal void VerifyDesktop()
        {
            if (Local) DesktopNative.VerifyDesktop(desktop);
            else PrivateStation.VerifyCurrent(desktop);
        }

        [DllImport("kernel32.dll")] private static extern SafeFileHandle OpenProcess(uint mask, bool inherit, uint pid);
        [DllImport("advapi32.dll", SetLastError=true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out SafeFileHandle token);

        [DllImport("advapi32.dll", SetLastError=true)]
        private static extern bool GetTokenInformation(SafeFileHandle token, int type, out int value, int bytes, out int used);

        private static bool Sample(string target)
        {
            return target == ApplicationChannel.Demo || target == ApplicationChannel.Drawing;
        }

        private static string Resolve(string target)
        {
            if (Sample(target)) return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ApplicationChannel.Worker);
            if (target == ApplicationChannel.CharacterMap) return Path.Combine(Environment.SystemDirectory, "charmap.exe");
            if (target == ApplicationChannel.FontSample) return Path.Combine(Environment.SystemDirectory, "fontview.exe");
            return ApplicationChannel.CheckProgram(target);
        }

        internal static string Digest(Stream stream)
        {
            using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
        }

        internal static void Start(AgentChannel channel, string target, bool canvas, bool managed, CancellationToken token,
            int widgets = 0, bool pythonProject = false)
        {
            if (pythonProject) CodeProject.CheckLaunch(target, canvas, managed, false, widgets);
            string path = Resolve(target);
            if (!Sample(target) && ApplicationChannel.Running(path)) throw new LiveFailure("running");
            if (target == ApplicationChannel.FontSample && canvas) throw new LiveFailure("unsupported");
            token.ThrowIfCancellationRequested();
            // Deny image replacement while the independent account reopens
            // the executable, checks the same bytes and starts the child.
            using (new AuthorizedFolder(Path.GetDirectoryName(path)))
            using (var lease = File.OpenRead(path))
            {
                string digest = Digest(lease);
                if (widgets!=0)
                {
                    if (managed || target!=path || CodeDocument.IsCode(path)) throw new LiveFailure("scope");
                    channel.PrepareWidgets(widgets);
                }
                if (managed)
                {
                    if (path != target) throw new LiveFailure("scope");
                    CheckManaged(path);
                    using (var worker=File.OpenRead(Resolve(ApplicationChannel.Demo)))
                        channel.CopySample(Digest(worker));
                }
                else if (Sample(target)) channel.CopySample(digest);
                else if (CodeDocument.IsCode(path)) channel.PrepareDocument();
                var request = new Map { { "op", "application" }, { "program", target },
                    { "digest", digest }, { "canvas", canvas }, { "managed", managed }, { "widgets", widgets } };
                if (pythonProject) request["pythonProject"] = true;
                var reply = channel.Call(request, token);
                if (!Equals(Wire.Field(reply,"ok"), true)) throw new LiveFailure(Wire.Field(reply,"error") as string);
                if (pythonProject)
                {
                    AgentProtocol.Keys(reply, "ok", "pythonProject");
                    AgentProtocol.Check(AgentProtocol.Flag(reply["pythonProject"]));
                }
                else AgentProtocol.Keys(reply, "ok");
            }
        }

        internal static void Serve(Stream stream, Map request, string desktop)
        {
            DesktopNative.SetProcessDPIAware();
            ApplicationJob app = null;
            NativeSurface surface;
            try
            {
                bool project = request.ContainsKey("pythonProject");
                if (project)
                {
                    AgentProtocol.Keys(request, "op", "program", "digest", "canvas", "managed", "widgets", "pythonProject");
                    AgentProtocol.Check(AgentProtocol.Flag(request["pythonProject"]));
                }
                else AgentProtocol.Keys(request, "op", "program", "digest", "canvas", "managed", "widgets");
                AgentProtocol.Check(Equals(request["op"], "application"));
                string target = AgentProtocol.Text(request["program"], 240);
                bool canvas = AgentProtocol.Flag(request["canvas"]), managed = AgentProtocol.Flag(request["managed"]);
                int widgets = AgentProtocol.Number(request["widgets"],0,6);
                if (project) CodeProject.CheckLaunch(target, canvas, managed, false, widgets);
                if (target == ApplicationChannel.FontSample && canvas) throw new LiveFailure("scope");
                app = new ApplicationJob(desktop, target, AgentProtocol.Text(request["digest"], 64), managed, widgets, project);
                if (app.Editor!=null) app.Editor.Connect();
                surface = new NativeSurface(desktop, app, canvas, target == ApplicationChannel.FontSample);
            }
            catch (Exception ex)
            {
                if (app != null) app.Dispose();
                LiveServer.Fail(stream, ex, ex is UnauthorizedAccessException || ex is FileGrantException ? "access" : "app_launch");
                return;
            }
            using (app)
            using (surface) LiveServer.Serve(stream, surface, app.Editor);
        }

        private static void CheckManaged(string path)
        {
            try
            {
                var architecture = System.Reflection.AssemblyName.GetAssemblyName(path).ProcessorArchitecture;
                if (architecture != System.Reflection.ProcessorArchitecture.MSIL &&
                    architecture != System.Reflection.ProcessorArchitecture.Amd64) throw new LiveFailure("managed");
            }
            catch (BadImageFormatException) { throw new LiveFailure("managed"); }
            catch (FileLoadException) { throw new LiveFailure("managed"); }
        }

        // Runs only inside the disposable GUI child after all private task checks.
        // No assembly is loaded for execution in the manager, broker or connector.
        internal static int RunManaged(string path, string digest)
        {
            ApplicationChannel.CheckProgram(path);
            using (new AuthorizedFolder(Path.GetDirectoryName(path)))
            using (var input=File.OpenRead(path))
            {
                if (Digest(input) != digest) throw new LiveFailure("image_changed");
                CheckManaged(path);
                // An invisible station has no touch InputPane. Older WPF hosts
                // can terminate on a control focus transition while requesting it.
                // Limit this opt-out to the disposable managed GUI process.
                AppContext.SetSwitch("Switch.System.Windows.Input.Stylus.DisableImplicitTouchKeyboardInvocation",true);
                return AppDomain.CurrentDomain.ExecuteAssembly(path,new string[0]);
            }
        }

        private ApplicationJob(string station, string target, string digest, bool managed, int widgets, bool pythonProject)
        {
            desktop = station;
            PrivateStation.VerifyCurrent(desktop);
            using (var identity = WindowsIdentity.GetCurrent())
            {
                user = identity.User;
                if (!AgentProgram.Standard(user) || !String.Equals(Environment.UserName, AgentIdentity.Name,
                    StringComparison.OrdinalIgnoreCase)) throw new LiveFailure("scope");
            }
            if (!Sample(target) && Path.IsPathRooted(target) && !File.Exists(target)) throw new LiveFailure("access");
            string path = Resolve(target);
            if (pythonProject)
            {
                if (path != target || !CodeDocument.IsCode(path)) throw new LiveFailure("scope");
                CodeProject.CheckDesktop(user);
            }
            string image = path;
            string args = "";
            DrawForms = Sample(target) || managed;
            WidgetMajor=widgets;
            QtWidgets = widgets!=0;
            if (QtWidgets && (widgets!=5 && widgets!=6 || DrawForms || path!=target || CodeDocument.IsCode(path)))
                throw new LiveFailure("scope");
            if (managed)
            {
                if (target != path) throw new LiveFailure("scope");
                CheckManaged(path);
                image = Resolve(ApplicationChannel.Demo);
                args = "private-managed \"" + desktop + "\" " + self + " \"" + path + "\" " + digest;
            }
            else if (DrawForms) args = "private-" + target + " \"" + desktop + "\" " + self;
            if (target == ApplicationChannel.FontSample)
            {
                args = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Fonts\arial.ttf");
                if (!File.Exists(args) || args.IndexOfAny(new[] { '"', '\r', '\n' }) >= 0) throw new LiveFailure("unsupported");
            }
            // Same invisible station as the authenticated standard-user worker.
            // The outer job reaps this inner job even if the manager crashes.
            job = DesktopNative.NewJob(true);
            try
            {
                using (new AuthorizedFolder(Path.GetDirectoryName(path)))
                using (var lease = File.OpenRead(path))
                {
                    if (Digest(lease) != digest) throw new LiveFailure("image_changed");
                    if (CodeDocument.IsCode(path))
                    {
                        if (managed || System.Diagnostics.FileVersionInfo.GetVersionInfo(path).ProductName!="Visual Studio Code")
                            throw new LiveFailure("unsupported");
                        Editor=new CodeDocument(this,user.Value,out args,pythonProject,path);
                    }
                    DesktopNative.Child child;
                    using (var widgetLease=QtWidgets ? WidgetRuntime.Pin(path,widgets) : null)
                        child = Editor != null ? Editor.View.Launch(job,image,args,desktop,Path.GetDirectoryName(path)) :
                            DesktopNative.LaunchChild(job,image,args,desktop,Path.GetDirectoryName(path),
                                QtWidgets ? WidgetRuntime.EnvironmentBlock(desktop,self) : null);
                    PrimaryPid = child.pid;
                    try
                    {
                        // Fast launchers may have yielded to their own child
                        // already. Every window gets its own independent check.
                        if (DesktopNative.WaitForSingleObject(child.process, 0) == 258 && !Matches(child.process) &&
                            DesktopNative.WaitForSingleObject(child.process, 0) == 258) throw new LiveFailure("scope");
                    }
                    finally { DesktopNative.CloseHandle(child.process); }
                }
            }
            catch (Win32Exception ex)
            {
                Dispose();
                throw new LiveFailure(ex.NativeErrorCode == 740 ? "elevation" : ex.NativeErrorCode == 5 ? "access" : "app_launch");
            }
            catch { Dispose(); throw; }
        }

        private bool Matches(IntPtr process)
        {
            SafeFileHandle token;
            bool member;
            if ((!Local && (!LiveCommon.IsProcessInJob(process, job, out member) || !member)) || !OpenProcessToken(process, 8, out token)) return false;
            using (token)
            using (var id = new WindowsIdentity(token.DangerousGetHandle()))
            {
                // A query-only child token is sufficient. WindowsPrincipal.IsInRole
                // would try to duplicate it for impersonation. Never request that right.
                int type, elevated, used;
                return user.Equals(id.User) &&
                    GetTokenInformation(token, 18, out type, 4, out used) && used == 4 && (type == 1 || Local && type == 3) &&
                    GetTokenInformation(token, 20, out elevated, 4, out used) && used == 4 && elevated == 0;
            }
        }

        internal bool Own(uint pid)
        {
            if (pid == 0 || pid == self || Volatile.Read(ref closed) != 0) return false;
            try
            {
                using (var process = OpenProcess(0x1000, false, pid))
                    return !process.IsInvalid && (!Local || LocalMember(pid)) && Matches(process.DangerousGetHandle());
            }
            catch { return false; }
        }

        internal bool Valid
        {
            get
            {
                if (Volatile.Read(ref closed) != 0) return false;
                try { VerifyDesktop(); return Local ? LocalMember(self) : LiveCommon.HasMembers(job); }
                catch { return false; }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref closed, 1) == 0)
            {
                try { if (Editor!=null) Editor.Dispose(); }
                finally { LiveCommon.Stop(job); }
            }
        }
    }
}
