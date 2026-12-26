using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using LightSpace;

internal static class FileTaskTests
{
    private static string root;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch (InvalidOperationException error)
        {
            Require(error.Message.IndexOf(root, StringComparison.OrdinalIgnoreCase) == -1, "Host path leaked");
            return;
        }
        throw new Exception("Accepted " + message);
    }

    private static string Create(string name, string text)
    {
        string path = Path.Combine(root, name);
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return path;
    }

    private static void RoundTrip()
    {
        string input = Create("甲.txt", "原始\r\n第一行");
        string bom = Create("B.MD", "unused");
        File.WriteAllText(bom, "带 BOM", new UTF8Encoding(true));
        Create("其他.png", "ignored");
        Create(".hidden.txt", "ignored");
        string nested = Path.Combine(root, "nested");
        Directory.CreateDirectory(nested);
        Create(@"nested\private.txt", "not granted");
        using (var task = FileTask.Create(root, true))
        {
            Require(task.ListInputs().Length == 2, "File filter failed");
            Require(task.ListInputs().Contains("甲.txt"), "Missing Chinese input");
            File.WriteAllText(input, "changed");
            File.Delete(bom);
            Require(task.ReadInput("甲.txt") == "原始\r\n第一行", "Input was not frozen");
            Require(task.ReadInput("b.md") == "带 BOM", "BOM or deletion handling failed");
            Reject(() => task.ReadInput(@"nested\private.txt"), "nested path");
            Reject(() => task.ReadInput(input), "absolute path");
            Reject(() => task.ReadInput("其他.png"), "unapproved input");
            foreach (string invalid in new[] { null, "", @"..\outside.txt", "name.txt:stream.txt", "NUL.txt",
                "LPT1.txt", "CONOUT$.txt", "nul .txt", ".hidden.txt", "a\u202Etxt.md", "evil.cmd",
                @"\\server\share\a.txt", "C:relative.txt", "a..", "a*.md", "a.txt ", "a\ud800.txt" })
                Reject(() => task.WriteOutput(invalid, "bad"), "invalid output name");
            Reject(() => task.WriteOutput("含空字符.txt", "ab\0z"), "binary output");
            Reject(() => task.WriteOutput("超长.md", new string('中', FileWire.MaxBytes / 3 + 1)), "oversize UTF-8 output");
            Reject(() => task.WriteOutput("bad.txt", "\ud800"), "invalid Unicode");
            Require(task.ListOutputs().Length == 0, "Rejected output persisted");
            const string product = "整理结果\n\n需要核对 🎨";
            task.WriteOutput("结果.md", product);
            Require(task.ReadOutput("结果.md") == product, "Output round-trip failed");
            Reject(() => task.WriteOutput("结果.MD", "overwrite"), "result overwrite");
            Reject(() => task.ExportOutput("结果.md", input), "existing destination");
            Require(File.ReadAllText(input) == "changed", "Original modified");
            string result = Path.Combine(root, "导出结果.md");
            Require(!File.Exists(result), "Unexpected export");
            task.ExportOutput("结果.md", result);
            Require(File.ReadAllText(result) == product, "Export failed");
            Require(File.ReadAllBytes(result).SequenceEqual(FileWire.Utf8.GetBytes(product)), "Export bytes differ");
            Reject(() => task.ExportOutput("结果.md", Path.Combine(root, "payload.cmd")), "executable extension");
        }
        Console.WriteLine("PASS selected UTF-8 text, frozen input, no path traversal, reviewed export, collision protection");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLink(string newPath, string existingPath, IntPtr reserved);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DuplicateHandle(IntPtr sourceProcess, Microsoft.Win32.SafeHandles.SafeFileHandle file,
        IntPtr targetProcess, out IntPtr duplicate, uint access, bool inherit, uint options);

    // Test-only fault injection. Simulate an execution process retaining a granted
    // file handle after the manager closed its own copy. No worker opcode for this.
    private static string RetainExclusiveRead(Process worker)
    {
        string path = Create("held.txt", "fixture");
        using (var local = Process.GetCurrentProcess())
        using (var original = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            IntPtr remote;
            Require(DuplicateHandle(local.Handle, original.SafeFileHandle, worker.Handle,
                out remote, 0x100001 /* SYNCHRONIZE | FILE_READ_DATA */, false, 0) && remote != IntPtr.Zero,
                "Could not pass test handle to worker");
        }
        try
        {
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) { }
            throw new Exception("Worker did not retain the injected handle");
        }
        catch (IOException error)
        {
            Require((error.HResult & 0xffff) == 32 /* ERROR_SHARING_VIOLATION */, "Unexpected failure reopening test file");
        }
        return path;
    }

    private static void CheckReleased(string path)
    {
        using (var reopened = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Require(reopened.Length == 7, "File changed while locked");
    }

    private static void GuardChecks()
    {
        string folder = Path.Combine(root, "test");
        Directory.CreateDirectory(folder);
        string bad = Path.Combine(folder, "bad.txt");
        string source = Create("outside.txt", "not shared");
        Require(CreateHardLink(bad, source, IntPtr.Zero), "Could not create test hardlink");
        Reject(() => { using (FileTask.Create(folder, true)) { } }, "hard link");
        File.Delete(bad);
        File.WriteAllBytes(bad, new byte[]{ 0xc3, 0x28 });
        Reject(() => { using (FileTask.Create(folder, false)) { } }, "invalid UTF-8");
        File.WriteAllBytes(bad, new byte[FileWire.MaxBytes + 1]);
        Reject(() => { using (FileTask.Create(folder, false)) { } }, "oversize input");
        File.Delete(bad);
        using (var task = FileTask.Create(null, false))
        {
            Require(task.ListInputs().Length == 0, "Unexpected input for empty task");
            Reject(() => task.WriteOutput("result.txt","x"), "output on read-only task");
        }
        using (var approved = new AuthorizedFolder(folder))
        {
            Reject(() => approved.ExportNew("rollback.txt", h => { throw new InvalidOperationException("synthetic failure"); }), "write failure");
            Require(!File.Exists(Path.Combine(folder, "rollback.txt")), "Incomplete export remained");
        }
        Console.WriteLine("PASS hard-link refusal, encoding and size limits, read-only grant, partial export cleanup");
    }

    private static void LimitsAndWorkerChecks()
    {
        using (var task = FileTask.Create(null, true))
        {
            for (int i = 0; i < FileWire.MaxFiles; i++)
                task.WriteOutput(i + ".md", "");
            Reject(() => task.WriteOutput("extra.md", ""), "file count above quota");
            Require(task.ListOutputs().Length == FileWire.MaxFiles, "File count changed after rejection");
        }
        using (var task = FileTask.Create(null, true))
        {
            string bytes = new string('A', FileWire.MaxBytes);
            for (int i = 0; i < FileWire.MaxTotal / FileWire.MaxBytes; i++)
                task.WriteOutput("part" + i + ".txt", bytes);
            Reject(() => task.WriteOutput("full.txt", "x"), "output total larger than quota");
            Require(task.ReadOutput("part0.txt") == bytes, "Worker did not recover from rejection");
        }
        using (var worker = new FileWorkerHost())
        using (var process = Process.GetProcessById(worker.ProcessId))
        {
            worker.Exchange(FileCommand.Seal, 0, null, null);
            Reject(() => worker.Exchange(FileCommand.WriteOutput, 0, null, new byte[] { 72 }), "direct write on read-only worker");
            using (var source = File.OpenRead(Create("late.txt", "x")))
                Reject(() => worker.Exchange(FileCommand.Import, 1, source.SafeFileHandle, null), "late input grant");
            Require(worker.IsRunning, "Unexpected worker exit");
            process.Refresh();
            Console.WriteLine("INFO empty sealed worker, working set {0:F1} MiB, private bytes {1:F1} MiB, {2} handles",
                process.WorkingSet64 / 1048576d, process.PrivateMemorySize64 / 1048576d, process.HandleCount);
            string held = RetainExclusiveRead(process);
            worker.Interrupt();
            Require(process.WaitForExit(2500), "Job termination did not stop worker");
            Require(!worker.IsRunning, "Stopped worker still accepted requests");
            CheckReleased(held);
        }
        Console.WriteLine("PASS output count and byte quotas, sealed worker policy, worker and retained handle released on cancellation");
    }

    private static void IndependentGrants()
    {
        string folder = Path.Combine(root, "grants");
        Directory.CreateDirectory(folder);
        string input = Create(@"grants\same.txt", "first");
        using (var first = FileTask.Create(folder, true))
        {
            File.WriteAllText(input, "second");
            using (var second = FileTask.Create(folder, true))
            {
                Require(first.ReadInput("same.txt") == "first" && second.ReadInput("same.txt") == "second",
                    "Task input snapshots were mixed");
                first.WriteOutput("same.md", "one");
                second.WriteOutput("same.md", "two");
                Require(first.ReadOutput("same.md") == "one" && second.ReadOutput("same.md") == "two",
                    "Task outputs were mixed");
                first.Dispose();
                Require(!first.IsValid && second.IsValid && second.ReadOutput("same.md") == "two",
                    "Revocation affected a different task");
                using (var exclusive = File.Open(input, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    Require(exclusive.Length > 0, "Empty source");
            }
        }
        Console.WriteLine("PASS isolated concurrent grants, same-name files, released source handles, independent revocation");
    }

    private static void CrashCleanup()
    {
        var start = new ProcessStartInfo(typeof(FileTaskTests).Assembly.Location, "--orphan-test")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        using (var manager = Process.Start(start))
        {
            try
            {
                var ready = manager.StandardOutput.ReadLineAsync();
                Require(ready.Wait(12000), "Simulated manager did not respond");
                int workerId;
                Require(Int32.TryParse(ready.Result, out workerId), "Could not start test worker");
                using (var worker = Process.GetProcessById(workerId))
                {
                    string copy = worker.MainModule.FileName;
                    Guid id;
                    string basename = Path.GetFileNameWithoutExtension(copy);
                    const string prefix = "LightSpace-File-";
                    Require(String.Equals(Path.GetDirectoryName(copy), Path.GetTempPath().TrimEnd('\\'),
                        StringComparison.OrdinalIgnoreCase) && Path.GetExtension(copy) == ".exe" &&
                        basename.StartsWith(prefix, StringComparison.Ordinal) &&
                        Guid.TryParseExact(basename.Substring(prefix.Length), "N", out id), "Unexpected worker path");
                    string held = RetainExclusiveRead(worker);
                    manager.StandardInput.WriteLine("stop");
                    Require(manager.WaitForExit(3000) && manager.ExitCode == 31, "Simulated manager did not exit");
                    Require(worker.WaitForExit(3000), "Orphan worker survived manager exit");
                    CheckReleased(held);
                    for (int retry = 0; ; retry++)
                    {
                        try { File.Delete(copy); break; }
                        catch (IOException) { if (retry >= 12) throw; }
                        catch (UnauthorizedAccessException) { if (retry >= 12) throw; }
                        Thread.Sleep(30);
                    }
                }
            }
            finally
            {
                if (!manager.HasExited) { manager.Kill(); manager.WaitForExit(3000); }
            }
        }
        Console.WriteLine("PASS worker and retained handle released after manager exit without disposal");
    }

    private static void Revoke()
    {
        var task = FileTask.Create(null, true);
        try
        {
            task.WriteOutput("read.txt",new string('a',FileWire.MaxBytes));
            Exception unexpected = null;
            using (var started = new ManualResetEvent(false))
            {
                var t = new Thread(delegate()
                {
                    try
                    {
                        for (int i = 0; i < 100; i++)
                        {
                            Require(task.ReadOutput("read.txt").Length == FileWire.MaxBytes, "Truncated result");
                            started.Set();
                        }
                    }
                    catch (InvalidOperationException) { }
                    catch (Exception ex) { unexpected = ex; }
                });
                t.Start();
                Require(started.WaitOne(5000), "Worker failed to read");
                task.Dispose();
                Require(t.Join(3000), "Revocation stalled");
                if (unexpected != null) throw unexpected;
            }
            Reject(() => task.ReadOutput("read.txt"), "post-revoke read");
            Reject(() => task.WriteOutput("next.txt", "data"), "post-revoke write");
            Reject(() => task.ListInputs(), "post-revoke list");
            string path = Path.Combine(root,"after.txt");
            Reject(() => task.ExportOutput("read.txt",path), "post-revoke export");
            Require(!File.Exists(path), "Post-revoke file persisted");
        }
        finally { task.Dispose(); }
        Console.WriteLine("PASS concurrent revocation, duplicate disposal, late-call refusal");
    }

    public static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--orphan-test")
        {
            var host = new FileWorkerHost();
            Console.WriteLine(host.ProcessId);
            Console.ReadLine();
            GC.KeepAlive(host);
            Environment.Exit(31); // exit with no Dispose, as in a manager crash
        }
        root = Path.Combine(Path.GetTempPath(), "LightSpace-test-files-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            RoundTrip();
            GuardChecks();
            if (args.Length == 1)
            {
                Require((File.GetAttributes(args[0]) & FileAttributes.ReparsePoint) != 0, "Expected a test junction");
                Reject(() => { using (new AuthorizedFolder(args[0])) { } }, "linked folder");
                Reject(() => { using (new AuthorizedFolder(Path.Combine(args[0], "child"))) { } }, "linked ancestor");
                Console.WriteLine("PASS junction refusal on selected folder and ancestors");
            }
            LimitsAndWorkerChecks();
            IndependentGrants();
            Revoke();
            CrashCleanup();
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.ToString());
            return 1;
        }
        finally
        {
            Require((File.GetAttributes(root) & FileAttributes.ReparsePoint) == 0, "Unexpected test root redirection");
            foreach (var child in Directory.GetDirectories(root))
            {
                Require((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0, "Unexpected test subfolder redirection");
                foreach (string file in Directory.GetFiles(child)) File.Delete(file);
                Directory.Delete(child);
            }
            foreach (string file in Directory.GetFiles(root)) File.Delete(file);
            Directory.Delete(root);
        }
    }
}
