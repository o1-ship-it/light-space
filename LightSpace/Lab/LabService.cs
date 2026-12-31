using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Microsoft.Win32.SafeHandles;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // The manager already authenticates this particular agent and serializes
    // requests. Both nonces live only inside the current LiveServer.Reply call.
    internal sealed class PythonDispatch
    {
        private readonly Stream pipe;
        private readonly long deadline;
        private string resumed;

        internal PythonDispatch(Stream pipe, object value)
        {
            this.pipe = pipe;
            long ticks;
            AgentProtocol.Check(Int64.TryParse(AgentProtocol.Text(value, 19), NumberStyles.None,
                CultureInfo.InvariantCulture, out ticks) && ticks > 0 &&
                ticks <= checked(Stopwatch.GetTimestamp() + 3600L * Stopwatch.Frequency));
            deadline = ticks;
        }

        internal bool Expired { get { return Stopwatch.GetTimestamp() >= deadline; } }

        private string Notify()
        {
            string id = Guid.NewGuid().ToString("N");
            Wire.Write(pipe, Wire.Encode(new { ready = id }), 256);
            return id;
        }

        private void Acknowledge(string id, string denied)
        {
            var ack = Wire.Decode(Wire.Read(pipe, 256));
            AgentProtocol.Keys(ack, "ready", "allow");
            AgentProtocol.Check(Equals(ack["ready"], id));
            if (!AgentProtocol.Flag(ack["allow"])) throw new LiveFailure(denied);
        }

        internal void BeforeResume() { Acknowledge(Notify(), "expired"); }

        // No blocking read while the child is running. Consume this receipt
        // only after the job is closed and before sending the final reply.
        internal void Resumed() { resumed = Notify(); }
        internal void Finish() { if (resumed != null) Acknowledge(resumed, "partial"); }
    }

    // The authenticated, non-interactive agent can serve only one fixed engine.
    // Never accept command lines, file names, host paths or executable selectors.
    internal sealed class LabService
    {
        private readonly LabBox box;
        private readonly WaitHandle cancel;
        private readonly string engine, kit, native;
        private string material = "";
        private int count;
        private bool cleanupFailed;

        private LabService(string desktop, string language, WaitHandle signal)
        {
            box = new LabBox(desktop);
            cancel = signal;
            if (!LabSpec.Languages.Contains(language)) throw new InvalidDataException();
            engine = language;
            kit = Unpack("kit.zip", 128);
            if (LabSpec.Native(engine)) native = Unpack("native.zip", 384);
            if (engine == "csharp")
                File.WriteAllBytes(Path.Combine(kit, "LabConsole.exe"), Convert.FromBase64String(LabKits.ConsoleHost));
        }

        private string Unpack(string name, int megabytes)
        {
            string root = box.Folder(false);
            long left = megabytes * 1024L * 1024L;
            using (var package = new ZipArchive(File.OpenRead(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name))))
            {
                AgentProtocol.Check(package.Entries.Count > 0 && package.Entries.Count <= 6000);
                foreach (var item in package.Entries)
                {
                    var parts = item.FullName.Split('/');
                    AgentProtocol.Check(item.FullName.IndexOfAny(new[] { ':', '\\' }) < 0 &&
                        !parts.Any(p => p.Length == 0 || p.EndsWith(".") || p.EndsWith(" ")) && item.Length <= left);
                    string path = Path.GetFullPath(Path.Combine(root, item.FullName));
                    AgentProtocol.Check(path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase));
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (var stream = item.Open())
                    using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        stream.CopyTo(output);
                        AgentProtocol.Check(output.Length == item.Length);
                        left -= output.Length;
                    }
                }
            }
            return root;
        }

        private static Map Failure(string error) { return new Map { { "ok", false }, { "error", error } }; }

        private Map InScratch(Func<string, Map> action)
        {
            string root = box.Folder(true);
            try { return action(root); }
            finally
            {
                // Keep the unpacked runtime, never a previous run's source,
                // inputs or compiled program. Fail closed if cleanup is blocked.
                try { AgentFolder.RemoveScratch(root); }
                catch { cleanupFailed = true; throw; }
            }
        }

        private Map Document(string action, string format, string input)
        {
            return InScratch(root => ProcessDocument(action, format, input, root));
        }

        private Map ProcessDocument(string action, string format, string input, string root)
        {
            string script = Path.Combine(kit, "lightspace_docs.py");
            var job = box.Run(Path.Combine(kit, "python.exe"), "-I -B -X utf8 \"" + script + "\" " + action + " " + format,
                root, input, 12000, 1, 4 * 1024 * 1024, cancel);
            if (!job.Ok) return Failure(job.State);
            var output = Wire.Decode(job.Output);
            if (!AgentProtocol.Flag(output["ok"]))
            {
                AgentProtocol.Keys(output, "ok", "error");
                return Failure(AgentProtocol.Text(output["error"], 32));
            }
            if (action == "report")
            {
                AgentProtocol.Keys(output, "ok", "preview", "truncated", "data");
                AgentProtocol.Bytes(output["data"], LabSpec.OutputBytes);
            }
            else AgentProtocol.Keys(output, "ok", "preview", "truncated");
            AgentProtocol.Text(output["preview"], LabSpec.Material * 2);
            AgentProtocol.Flag(output["truncated"]);
            return output;
        }

        private Map Start(string source, object data)
        {
            var bytes = AgentProtocol.Bytes(data, LabSpec.InputBytes);
            if (source == "" && bytes.Length == 0)
                return new Map { { "ok", true }, { "preview", "" }, { "truncated", false } };
            AgentProtocol.Check(LabSpec.Materials.Contains(source) && bytes.Length > 0);
            var response = Document("read", source, (string)data);
            if (AgentProtocol.Flag(response["ok"])) material = (string)response["preview"];
            return response;
        }

        private string Clean(string text, string job)
        {
            foreach (string path in new[] { job, kit, native, AppDomain.CurrentDomain.BaseDirectory })
                if (path != null)
                {
                    foreach (string prefix in new[] { path, path.Replace('\\', '/') })
                    {
                        int i = 0;
                        while ((i = text.IndexOf(prefix, i, StringComparison.OrdinalIgnoreCase)) >= 0)
                        {
                            text = text.Remove(i, prefix.Length).Insert(i, ".");
                            i++;
                        }
                    }
                }
            return text;
        }

        private Map Execute(string code, string stdin, PythonDispatch dispatch)
        {
            LabSpec.ValidateProgram(code, stdin);
            try { return InScratch(root => CompileAndRun(root, code, stdin, dispatch)); }
            finally { if (dispatch != null) dispatch.Finish(); }
        }

        private Map CompileAndRun(string root, string code, string stdin, PythonDispatch dispatch)
        {
            string source = LabSpec.SourceName(engine);
            File.WriteAllText(Path.Combine(root, source), code, Wire.Utf8);
            if (material.Length != 0) File.WriteAllText(Path.Combine(root, "material.txt"), material, Wire.Utf8);
            LabBox.Result build = null, result;
            string program = Path.Combine(root, "solution.exe"), args = "";
            switch (engine)
            {
                case "python":
                    program = Path.Combine(kit, "python.exe");
                    args = "-I -B -X utf8 main.py";
                    break;
                case "cpp":
                case "c":
                    bool cpp = engine == "cpp";
                    string compiler = Path.Combine(native, "bin", cpp ? "clang++.exe" : "clang.exe");
                    string flags = cpp ? "-std=c++17 -stdlib=libc++ -isystem \"" + native + "/include/c++/v1\" " : "-std=c17 ";
                    flags += "-isystem \"" + native + "/include\" -static -fuse-ld=lld -rtlib=compiler-rt " +
                        "-unwindlib=libunwind -fno-color-diagnostics -ferror-limit=10 -Wl,--threads=2 ";
                    build = box.Run(compiler, flags + source + " -o solution.exe", root, "", 12000, 6, 65536, cancel);
                    break;
                case "java":
                    build = box.Run(Path.Combine(LabSpec.JavaBin(), "javac.exe"),
                        "-J-Xmx128m -J-XX:-UsePerfData -J-XX:ActiveProcessorCount=2 -encoding UTF-8 -proc:none Main.java",
                        root, "", 12000, 1, 65536, cancel);
                    program = Path.Combine(LabSpec.JavaBin(), "java.exe");
                    args = "-Xmx128m -XX:-UsePerfData -XX:ActiveProcessorCount=2 -Dfile.encoding=UTF-8 " +
                        "-Dstdout.encoding=UTF-8 -Dstderr.encoding=UTF-8 -cp . Main";
                    break;
                case "csharp":
                    program = Path.Combine(kit, "LabConsole.exe");
                    build = box.Run(LabSpec.Csc(), "/nologo /utf8output /codepage:65001 /out:solution.exe Main.cs",
                        root, "", 12000, 2, 65536, cancel);
                    break;
                default: throw new InvalidOperationException();
            }

            bool compiled = build == null || build.Ok;
            if (compiled) result = box.Run(program, args, root, stdin, 5000, 1, 65536, cancel, dispatch);
            else result = build;
            return new Map {
                { "ok", true }, { "phase", compiled ? "run" : "compile" }, { "state", result.State },
                { "exit", result.Exit }, { "milliseconds", (int)(result.Milliseconds + (compiled && build != null ? build.Milliseconds : 0)) },
                { "stdout", compiled ? Clean(result.Output, root) : "" }, { "stderr", compiled ? Clean(result.Error, root) : "" },
                { "diagnostics", build == null ? "" : Clean(build.Output + build.Error, root) }
            };
        }

        private Map Handle(Map request, Stream pipe)
        {
            var action = AgentProtocol.Text(request["op"], 16);
            if (++count > 100) return Failure("quota");
            if (action == "run" && engine != "documents")
            {
                PythonDispatch dispatch = null;
                if (engine == "python")
                {
                    AgentProtocol.Keys(request, "op", "code", "stdin", "deadline");
                    dispatch = new PythonDispatch(pipe, request["deadline"]);
                }
                else AgentProtocol.Keys(request, "op", "code", "stdin");
                return Execute(AgentProtocol.Text(request["code"], LabSpec.Source),
                    AgentProtocol.Text(request["stdin"], LabSpec.Input), dispatch);
            }
            if (action == "report")
            {
                AgentProtocol.Keys(request, "op", "format", "title", "text");
                var title = AgentProtocol.Text(request["title"], 72);
                var text = AgentProtocol.Text(request["text"], LabSpec.Report);
                var fmt = AgentProtocol.Text(request["format"], 4);
                LabSpec.ValidateReport(fmt, title, text);
                return Document("report", fmt, Wire.Encode(new { title, text }));
            }
            throw new InvalidDataException();
        }

        private sealed class StopEvent : WaitHandle
        {
            internal StopEvent(int handle) { SafeWaitHandle = new SafeWaitHandle(new IntPtr(handle), true); }
        }

        internal static void Serve(Stream pipe, Map first, string desktop)
        {
            AgentProtocol.Keys(first, "op", "language", "source", "data", "signal");
            using (var signal = new StopEvent(AgentProtocol.Number(first["signal"], 4, Int32.MaxValue)))
            {
                LabService service = null;
                Map request = first;
                while (true)
                {
                    Map reply;
                    try
                    {
                        if (request == first)
                        {
                            service = new LabService(desktop, AgentProtocol.Text(first["language"], 12), signal);
                            reply = service.Start(AgentProtocol.Text(first["source"], 4), first["data"]);
                            first.Clear();
                        }
                        else reply = service.Handle(request, pipe);
                    }
                    catch (LiveFailure refused) { reply = Failure(refused.Code); }
                    catch (OperationCanceledException) { reply = Failure("cancelled"); }
                    catch (TimeoutException) { reply = Failure("timeout"); }
                    catch (Win32Exception) { reply = Failure("toolchain"); }
                    catch { reply = Failure("operation"); }
                    if (service != null && service.cleanupFailed) reply = Failure("cleanup");
                    Wire.Write(pipe, Wire.Encode(reply), Wire.MaxReply);
                    if (service == null || service.cleanupFailed) return;
                    request = Wire.Decode(Wire.Read(pipe, Wire.MaxRequest));
                }
            }
        }
    }
}
