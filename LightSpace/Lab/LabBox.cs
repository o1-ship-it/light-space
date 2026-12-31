using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace LightSpace
{
    // Only the independent-account worker calls this code. Never fall back
    // to the original token. This is a low-integrity restricted process,
    // not a network sandbox. Only run source the operator has reviewed.
    internal sealed class LabBox
    {
        internal sealed class Result
        {
            internal int Exit;
            internal long Milliseconds;
            internal string State, Output, Error;
            internal bool Ok { get { return State == "ok"; } }
        }

        private readonly string desktop;
        private readonly SecurityIdentifier sid;
        private static readonly IntPtr Zero = IntPtr.Zero;
        internal LabBox(string path)
        {
            PrivateStation.VerifyCurrent(path);
            desktop = path;
            sid = FileIsolation.TaskSid(Guid.ParseExact(path.Substring(path.Length - 32), "N"));
        }

        private static SecurityIdentifier Scratch(string path)
        {
            return FileIsolation.TaskSid(Guid.ParseExact(path.Substring(path.Length - 32), "N"));
        }

        internal string Folder(bool writable)
        {
            string path = Path.Combine(Path.GetTempPath(), (writable ? "job-" : "kit-") + Guid.NewGuid().ToString("N"));
            var run = Scratch(path);
            // Only the scratch SID is writable within this task. A fresh SID
            // per invocation keeps older scratch files out of the next run.
            var owner = Directory.GetAccessControl(AppDomain.CurrentDomain.BaseDirectory, AccessControlSections.Owner)
                .GetOwner(typeof(SecurityIdentifier));
            string acl = "D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;" + owner.Value + ")(A;OICI;FA;;;" + AgentIdentity.Operator.Value + ")" +
                (writable ? "(A;;0x1200af;;;" + run.Value + ")(A;OICIIO;0x1301bf;;;" + run.Value +
                ")S:(ML;OICI;NW;;;LW)" : "(A;OICI;0x1200a9;;;" + sid.Value + ")");
            var descriptor = new RawSecurityDescriptor(acl);
            byte[] data = new byte[descriptor.BinaryLength];
            descriptor.GetBinaryForm(data, 0);
            var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                var sa = new Attributes { size = Marshal.SizeOf(typeof(Attributes)), security = pin.AddrOfPinnedObject() };
                Check(CreateDirectory(path, ref sa));
            }
            finally { pin.Free(); }
            return path;
        }

        private static void Check(bool ok)
        {
            if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        private static IntPtr EnvironmentFor(string root, string bin)
        {
            var vars = new SortedDictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in new[] { "SystemRoot", "SystemDrive", "windir", "OS", "PROCESSOR_ARCHITECTURE", "NUMBER_OF_PROCESSORS" })
                vars[key] = Environment.GetEnvironmentVariable(key);
            vars["PATH"] = bin + ";" + Environment.SystemDirectory;
            vars["TEMP"] = vars["TMP"] = vars["HOME"] = vars["USERPROFILE"] = vars["APPDATA"] = vars["LOCALAPPDATA"] = root;
            vars["LANG"] = "C.UTF-8";
            var block = new StringBuilder();
            foreach (var pair in vars) block.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
            return Marshal.StringToHGlobalUni(block.ToString());
        }

        private void Verify(IntPtr process, SafeFileHandle job, SecurityIdentifier scratch)
        {
            bool member;
            Check(IsProcessInJob(process, job, out member) && member);
            SafeFileHandle token;
            Check(OpenProcessToken(process, 8, out token));
            using (token)
            using (var current = WindowsIdentity.GetCurrent())
            {
                IntPtr p = Marshal.AllocHGlobal(4096);
                try
                {
                    int n;
                    Check(GetTokenInformation(token, 1, p, 4096, out n));
                    if (!current.User.Equals(new SecurityIdentifier(Marshal.ReadIntPtr(p)))) throw new UnauthorizedAccessException();
                    Check(IsTokenRestricted(token));
                    Check(GetTokenInformation(token, 11, p, 4096, out n));
                    int count = Marshal.ReadInt32(p);
                    bool found = false, scoped = false;
                    for (int i = 0; i < count; i++)
                    {
                        var item = new SecurityIdentifier(Marshal.ReadIntPtr(p, IntPtr.Size * (1 + i * 2)));
                        found |= sid.Equals(item);
                        scoped |= scratch.Equals(item);
                    }
                    if (!found || !scoped) throw new UnauthorizedAccessException();
                    Check(GetTokenInformation(token, 25, p, 4096, out n));
                    if (new SecurityIdentifier(Marshal.ReadIntPtr(p)).Value != "S-1-16-4096") throw new UnauthorizedAccessException();
                }
                finally { Marshal.FreeHGlobal(p); }
            }
        }

        // Only stdin, stdout and stderr are inherited. Install both the
        // nested job and restricted identity before any user code can execute.
        private DesktopNative.Child Start(string exe, string args, string root, SafeFileHandle job,
            AnonymousPipeServerStream input, AnonymousPipeServerStream output, AnonymousPipeServerStream error)
        {
            var si = new Extended();
            si.basic.size = Marshal.SizeOf(typeof(Extended));
            si.basic.desktop = desktop;
            si.basic.flags = 0x101;
            si.basic.input = input.ClientSafePipeHandle.DangerousGetHandle();
            si.basic.output = output.ClientSafePipeHandle.DangerousGetHandle();
            si.basic.error = error.ClientSafePipeHandle.DangerousGetHandle();
            IntPtr size = Zero;
            InitializeProcThreadAttributeList(Zero, 2, 0, ref size);
            if (size == Zero) throw new Win32Exception();
            IntPtr env = EnvironmentFor(root, Path.GetDirectoryName(exe));
            IntPtr info = Marshal.AllocHGlobal(4 * IntPtr.Size);
            si.attributes = Marshal.AllocHGlobal(size);
            bool ready = false;
            try
            {
                Check(InitializeProcThreadAttributeList(si.attributes, 2, 0, ref size));
                ready = true;
                var handles = info;
                Marshal.Copy(new[] {si.basic.input,si.basic.output,si.basic.error,job.DangerousGetHandle()}, 0, handles, 4);
                Put(si.attributes, 0x20002, handles, 3 * IntPtr.Size);
                Put(si.attributes, 0x2000d, IntPtr.Add(handles, 3 * IntPtr.Size), IntPtr.Size);
                var cmd = new StringBuilder("\"" + exe + "\" " + args);
                DesktopNative.Child child;
                using (var token = FileIsolation.BootstrapToken(sid, Scratch(root)))
                {
                    Lower(token);
                    if (!CreateProcessAsUser(token, exe, cmd, Zero, Zero, true, 0x08080404, env, root, ref si, out child))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcessAsUser: " + Marshal.GetLastWin32Error());
                }
                return child;
            }
            finally
            {
                if (ready) DeleteProcThreadAttributeList(si.attributes);
                Marshal.FreeHGlobal(info);
                Marshal.FreeHGlobal(si.attributes);
                Marshal.FreeHGlobal(env);
                GC.KeepAlive(job);
            }
        }

        private static void Lower(SafeFileHandle token)
        {
            var low = new SecurityIdentifier("S-1-16-4096");
            int size = low.BinaryLength;
            byte[] bytes = new byte[size];
            low.GetBinaryForm(bytes, 0);
            var p = Marshal.AllocHGlobal(2 * IntPtr.Size + size);
            try
            {
                var label = IntPtr.Add(p, 2 * IntPtr.Size);
                Marshal.Copy(bytes, 0, label, size);
                Marshal.WriteIntPtr(p, label);
                Marshal.WriteInt32(p, IntPtr.Size, 32);
                Check(SetTokenInformation(token, 25, p, 2 * IntPtr.Size + size));
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        [DllImport("advapi32.dll", SetLastError=true)] private static extern bool SetTokenInformation(SafeFileHandle token, int type, IntPtr data, int length);
        [DllImport("advapi32.dll", SetLastError=true)] private static extern bool IsTokenRestricted(SafeFileHandle token);
        private static void Put(IntPtr p, int key, IntPtr value, int bytes)
        {
            Check(UpdateProcThreadAttribute(p, 0, (IntPtr)key, value, (IntPtr)bytes, Zero, Zero));
        }

        private static string Pump(Stream pipe, int max, Action overflow)
        {
            using (var data = new MemoryStream())
            {
                byte[] buffer = new byte[4096];
                try
                {
                    int n;
                    while ((n = pipe.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        int accepted = Math.Min(n, max - (int)data.Length);
                        data.Write(buffer, 0, accepted);
                        if (n != accepted) { overflow(); break; }
                    }
                }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
                return Encoding.UTF8.GetString(data.ToArray()).Replace('\0','\uFFFD');
            }
        }

        internal Result Run(string exe, string args, string root, string stdin, int timeout, int processes,
            int outputLimit = 65536, WaitHandle cancel = null, PythonDispatch dispatch = null)
        {
            PrivateStation.VerifyCurrent(desktop);
            if (cancel != null && cancel.WaitOne(0) || dispatch != null && dispatch.Expired)
                throw new OperationCanceledException();
            var watch = Stopwatch.StartNew();
            using (var job = CreateJobObject(Zero, null))
            using (var input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable))
            using (var output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable))
            using (var errors = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable))
            {
                Check(!job.IsInvalid);
                var limits = new Limits { flags = 0x2000 | 8 | 0x200 | 0x400, count = (uint)processes,
                    memory = (UIntPtr)(512U * 1024 * 1024) };
                Check(SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(typeof(Limits))));
                var child = Start(exe, args, root, job, input, output, errors);
                bool joined = false;
                try
                {
                    input.DisposeLocalCopyOfClientHandle();
                    output.DisposeLocalCopyOfClientHandle();
                    errors.DisposeLocalCopyOfClientHandle();
                    Verify(child.process, job, Scratch(root));
                    if (dispatch != null) dispatch.BeforeResume();
                    int over = 0;
                    Action cutoff = delegate { Interlocked.Exchange(ref over, 1); TerminateJobObject(job, 9); };
                    var stdout = Task.Run(() => Pump(output, outputLimit, cutoff));
                    var stderr = Task.Run(() => Pump(errors, 32768, cutoff));
                    // Include time spent waiting for the manager's answer.
                    if (cancel != null && cancel.WaitOne(0) || dispatch != null && dispatch.Expired)
                        throw new OperationCanceledException();
                    uint previous = ResumeThread(child.thread);
                    Check(previous != UInt32.MaxValue);
                    if (dispatch != null)
                    {
                        AgentProtocol.Check(previous == 1);
                        dispatch.Resumed();
                    }
                    var send = Task.Run(delegate
                    {
                        try { byte[] bytes = Wire.Utf8.GetBytes(stdin); input.Write(bytes, 0, bytes.Length); }
                        catch (IOException) { }
                        finally { input.Dispose(); }
                    });
                    string failure = null;
                    for (;;)
                    {
                        uint wait = DesktopNative.WaitForSingleObject(child.process, 25);
                        Check(wait == 0 || wait == 258);
                        if (cancel != null && cancel.WaitOne(0) || dispatch != null && dispatch.Expired) failure = "cancelled";
                        else if (AccountingFor(job).writeBytes > 32UL * 1024 * 1024) failure = "write_limit";
                        else if (wait == 0) break;
                        else if (watch.ElapsedMilliseconds >= timeout) failure = "timeout";
                        if (failure != null) break;
                    }
                    Check(TerminateJobObject(job, 9));
                    if (!Task.WaitAll(new Task[] { stdout, stderr, send }, 2500)) throw new TimeoutException();
                    Join(job, child.process);
                    joined = true;
                    int code;
                    Check(GetExitCodeProcess(child.process, out code));
                    return new Result { State = over != 0 ? "output_limit" : failure ?? (code == 0 ? "ok" : "error"),
                        Output = stdout.Result, Error = stderr.Result, Exit = code, Milliseconds = watch.ElapsedMilliseconds };
                }
                finally
                {
                    try
                    {
                        if (dispatch != null && !joined)
                        {
                            // A denied, still suspended child also owns handles.
                            Check(TerminateJobObject(job, 9));
                            Join(job, child.process);
                        }
                        else TerminateJobObject(job, 9);
                    }
                    finally
                    {
                        DesktopNative.CloseHandle(child.thread);
                        DesktopNative.CloseHandle(child.process);
                    }
                }
            }
        }

        private static void Join(SafeFileHandle job, IntPtr process)
        {
            if (DesktopNative.WaitForSingleObject(process, 2000) != 0) throw new TimeoutException();
            for (int i = 0; AccountingFor(job).active != 0; i++)
            {
                if (i >= 100) throw new TimeoutException("未确认实验进程全部结束。");
                Thread.Sleep(10);
            }
        }

        private static Accounting AccountingFor(SafeFileHandle job)
        {
            Accounting info;
            Check(QueryInformationJobObject(job, 8, out info, Marshal.SizeOf(typeof(Accounting)), IntPtr.Zero));
            return info;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Accounting
        {
            internal long totalUser, totalKernel, user, kernel;
            internal uint faults, total, active, terminated;
            internal ulong reads, writes, other, readBytes, writeBytes, otherBytes;
        }
        [DllImport("kernel32.dll", SetLastError=true)]
        private static extern bool QueryInformationJobObject(SafeFileHandle job, int type, out Accounting info, int size, IntPtr used);

        [StructLayout(LayoutKind.Sequential)]
        private struct Extended { internal DesktopNative.Startup basic; internal IntPtr attributes; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Attributes { internal int size; internal IntPtr security; internal int inherit; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Limits
        {
            internal long time, jobTime;
            internal uint flags;
            internal UIntPtr min, max;
            internal uint count;
            internal UIntPtr affinity;
            internal uint priority, sched;
            internal ulong r, w, o, rb, wb, ob;
            internal UIntPtr process, memory, peakProcess, peakMemory;
        }
        [DllImport("advapi32.dll", SetLastError=true)] private static extern bool OpenProcessToken(IntPtr p, uint access, out SafeFileHandle token);
        [DllImport("advapi32.dll", SetLastError=true)] private static extern bool GetTokenInformation(SafeFileHandle token, int type, IntPtr data, int length, out int used);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] private static extern bool CreateDirectory(string path, ref Attributes sa);
        [DllImport("advapi32.dll", CharSet=CharSet.Unicode, SetLastError=true)] private static extern bool CreateProcessAsUser(SafeFileHandle token, string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, int flags, IntPtr env, string dir, ref Extended si, out DesktopNative.Child child);
        [DllImport("kernel32.dll", SetLastError=true)] private static extern bool InitializeProcThreadAttributeList(IntPtr p, int count, int flags, ref IntPtr size);
        [DllImport("kernel32.dll", SetLastError=true)] private static extern bool UpdateProcThreadAttribute(IntPtr p, int flags, IntPtr key, IntPtr data, IntPtr size, IntPtr prev, IntPtr ret);
        [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr p);
        [DllImport("kernel32.dll", SetLastError=true)] private static extern uint ResumeThread(IntPtr h);
        [DllImport("kernel32.dll", SetLastError=true)] private static extern bool GetExitCodeProcess(IntPtr process, out int code);
        [DllImport("kernel32.dll", SetLastError=true)] private static extern SafeFileHandle CreateJobObject(IntPtr sa, string name);
        [DllImport("kernel32.dll", SetLastError=true)] private static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref Limits value, int size);
        [DllImport("kernel32.dll", SetLastError=true)] private static extern bool TerminateJobObject(SafeFileHandle job, uint status);
        [DllImport("kernel32.dll", SetLastError=true)] private static extern bool IsProcessInJob(IntPtr process, SafeFileHandle job, out bool member);
    }
}
