using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace LightSpace
{
    internal sealed class AgentProcess : IDisposable
    {
        private SafeFileHandle job, process;
        private bool enrolled;
#if LIGHTSPACE_CHECKS
        // The optional diagnostic is compiled into the QA manager only.
        private IDisposable lifetime;
#endif
        private int disposed;
        internal uint Pid { get; private set; }
        internal bool Alive
        {
            get
            {
                try { return Volatile.Read(ref disposed) == 0 && process != null && WaitForSingleObject(process, 0) == 258; }
                catch (ObjectDisposedException) { return false; }
            }
        }

        private static void Require(bool ok)
        {
            if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        private static IntPtr EnvironmentBlock(AgentFolder folder)
        {
            // Never inherit the desktop user's environment, shell, proxies, API keys
            // or application profile. Even TEMP is unique per task.
            var env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in new[] { "SystemRoot", "SystemDrive", "windir", "ProgramFiles", "ProgramFiles(x86)",
                "ProgramW6432", "ProgramData", "CommonProgramFiles", "CommonProgramFiles(x86)", "CommonProgramW6432",
                "PROCESSOR_ARCHITECTURE", "NUMBER_OF_PROCESSORS", "OS" })
            {
                string item = Environment.GetEnvironmentVariable(key);
                if (!String.IsNullOrEmpty(item)) env[key] = item;
            }
            env["PATH"] = Environment.SystemDirectory;
            env["USERNAME"] = AgentIdentity.Name;
            env["USERDOMAIN"] = Environment.MachineName;
            env["COMPUTERNAME"] = Environment.MachineName;
            env["USERPROFILE"] = folder.Home;
            env["HOMEDRIVE"] = folder.Home.Substring(0, 2);
            env["HOMEPATH"] = folder.Home.Substring(2);
            env["APPDATA"] = Path.Combine(folder.Home, "Roaming");
            env["LOCALAPPDATA"] = Path.Combine(folder.Home, "Local");
            env["TEMP"] = env["TMP"] = Path.Combine(folder.Home, "Temp");
            var block = new StringBuilder();
            foreach (var pair in env) block.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
            return Marshal.StringToHGlobalUni(block.ToString());
        }

        internal AgentProcess(AgentIdentity account, AgentFolder folder, string desktop, Guid key)
        {
            try
            {
                job = CreateJobObject(IntPtr.Zero, null);
                Require(!job.IsInvalid);
                // Descendants (including their own more restrictive nested jobs)
                // must stay in this outer task. Never allow breakaway.
                var limits = new Limits { Flags = 0x2000 | 0x0008, MaxActive = 48 };
                Require(SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(typeof(Limits))));
                var startup = new DesktopNative.Startup { size = Marshal.SizeOf(typeof(DesktopNative.Startup)),
                    desktop = desktop, flags = 1, show = 0 };
                var command = new StringBuilder("\"" + folder.Executable + "\" " + key.ToString("N") + " " +
                    DesktopNative.GetCurrentProcessId() + " " + account.Sid.Value + " \"" + desktop + "\"");
                DesktopNative.Child child = new DesktopNative.Child();
                IntPtr block = EnvironmentBlock(folder);
                try
                {
                    using (File.OpenRead(folder.Executable))
                        account.WithCredential(delegate(IntPtr password)
                        {
                            // Explicit local logon, never LOGON_NETCREDENTIALS_ONLY.
                            Require(CreateProcessWithLogonW(AgentIdentity.Name, ".", password, 1, folder.Executable,
                                command, 0x08000400, block, folder.Root, ref startup, out child));
                            return true;
                        });
                }
                finally { Marshal.FreeHGlobal(block); }
                process = new SafeFileHandle(child.process, true);
                DesktopNative.CloseHandle(child.thread);
                Pid = child.pid;
                // No suspended orphan window: before our handshake the fixed worker
                // can only connect and wait, with a bounded startup watchdog.
                Require(AssignProcessToJobObject(job, process));
                enrolled = true;
                bool contained;
                Require(IsProcessInJob(process, job, out contained));
                if (!contained) throw new InvalidOperationException("独立进程未加入本次任务。");
#if LIGHTSPACE_CHECKS
                if (Environment.GetEnvironmentVariable("LIGHTSPACE_TEST_LIFETIME")=="1")
                    lifetime=new UsageSample.ForegroundCheck(job);
#endif
            }
            catch { Dispose(); throw; }
        }

        // Only the already-enrolled, verified worker receives this one wait-only
        // event. The handle is valid in that process and is never inheritable.
        internal int CopyCancelEvent(SafeWaitHandle source)
        {
            if (!enrolled || !Alive) throw new InvalidOperationException("执行器已退出。");
            IntPtr handle;
            Require(DuplicateHandle(GetCurrentProcess(), source, process, out handle, 0x100000, false, 0));
            return handle.ToInt32();
        }
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DuplicateHandle(IntPtr from, SafeWaitHandle source, SafeFileHandle to,
            out IntPtr target, uint access, bool inherit, uint options);

        internal string ExitDescription()
        {
            uint status;
            return process != null && !process.IsClosed && GetExitCodeProcess(process, out status) ?
                "0x" + status.ToString("X8") : "未知";
        }

        internal uint Count
        {
            get
            {
                Accounting state;
                Require(QueryInformationJobObject(job, 1, out state, Marshal.SizeOf(typeof(Accounting)), IntPtr.Zero));
                return state.Active;
            }
        }

        internal void Interrupt()
        {
            try
            {
                if (enrolled) TerminateJobObject(job, 1);
                else if (process != null && !process.IsInvalid) TerminateProcess(process, 1);
            }
            catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            try
            {
                Interrupt();
                if (process != null && !process.IsInvalid && WaitForSingleObject(process, 4500) != 0)
                    throw new InvalidOperationException("独立执行器退出未确认。");
                if (enrolled)
                {
                    var watch = Stopwatch.StartNew();
                    while (Count != 0)
                    {
                        if (watch.ElapsedMilliseconds > 4500) throw new InvalidOperationException("存在未退出的任务进程。");
                        Thread.Sleep(20);
                    }
                }
            }
            finally
            {
                try
                {
#if LIGHTSPACE_CHECKS
                    if (lifetime!=null)
                    {
                        lifetime.Dispose();
                        Limits peak;
                        Accounting state;
                        Require(ReadLimits(job,9,out peak,Marshal.SizeOf(typeof(Limits)),IntPtr.Zero));
                        Require(QueryInformationJobObject(job,1,out state,Marshal.SizeOf(typeof(Accounting)),IntPtr.Zero));
                        Console.WriteLine("Job totals: processes {0}, remaining {1}, peak committed bytes {2}, CPU ms {3}",
                            state.Total,state.Active,peak.PeakJob.ToUInt64(),(state.TotalUser+state.TotalKernel)/10000);
                    }
#endif
                }
                finally
                {
                    if (job != null) job.Dispose();
                    if (process != null) process.Dispose();
                }
            }
        }

#if LIGHTSPACE_CHECKS
        [DllImport("kernel32.dll",EntryPoint="QueryInformationJobObject",SetLastError=true)]
        private static extern bool ReadLimits(SafeFileHandle job,int type,out Limits limits,int size,IntPtr used);
#endif
        [StructLayout(LayoutKind.Sequential)]
        private struct Limits
        {
            internal long ProcessTime, JobTime;
            internal uint Flags;
            internal UIntPtr Min, Max;
            internal uint MaxActive;
            internal UIntPtr Affinity;
            internal uint Priority, Scheduling;
            internal ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
            internal UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Accounting
        {
            internal long TotalUser, TotalKernel, User, Kernel;
            internal uint Faults, Total, Active, Terminated;
        }
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool CreateProcessWithLogonW(string user, string domain, IntPtr password, int logonFlags,
            string exe, StringBuilder args, uint creationFlags, IntPtr env, string cwd, ref DesktopNative.Startup startup,
            out DesktopNative.Child child);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateJobObject(IntPtr attrs, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref Limits limits, int size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool QueryInformationJobObject(SafeFileHandle job, int type, out Accounting state, int size, IntPtr used);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeFileHandle process);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool IsProcessInJob(SafeFileHandle process, SafeFileHandle job, out bool assigned);
        [DllImport("kernel32.dll")] private static extern bool TerminateJobObject(SafeFileHandle job, uint code);
        [DllImport("kernel32.dll")] private static extern bool TerminateProcess(SafeFileHandle process, uint code);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeFileHandle process, uint timeout);
        [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(SafeFileHandle process, out uint status);
    }
}
