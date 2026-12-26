using System;
using System.Linq;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // Directly check the inner protocol as well as the public MCP policy.
    // Every request uses a newly generated fixture in an isolated agent.
    internal static class AgentProtocolTests
    {
        private static Map Input(string name, byte[] value)
        {
            return new Map { { "name", name }, { "data", Convert.ToBase64String(value) } };
        }

        private static Map Start(bool write, params Map[] inputs)
        {
            return new Map { { "op", "files" }, { "writable", write }, { "inputs", inputs } };
        }

        private static Map Read(string name, bool output)
        {
            return new Map { { "op", "file_read" }, { "name", name }, { "output", output } };
        }

        private static Map Write(string name, string text)
        {
            return new Map { { "op", "file_put" }, { "name", name }, { "text", text } };
        }

        private static string Expect(AgentChannel channel, Map request, string error = null)
        {
            var result = channel.Call(request, CancellationToken.None);
            if (!Equals(Wire.Field(result, "ok"), error == null) || error != null &&
                (result.Count != 2 || !Equals(Wire.Field(result, "error"), error)))
                throw new InvalidOperationException("Unexpected boundary response for " + request["op"] +
                    ", expected " + (error ?? "success") + ", got " + Wire.Field(result, "error"));
            return Wire.Field(result, "text") as string;
        }

        private static void Reject(Map request, string error, bool files = true)
        {
            using (var channel = new AgentChannel(CancellationToken.None, files)) Expect(channel, request, error);
        }

        internal static void Run()
        {
            var sample = Input("one.txt", Wire.Utf8.GetBytes("只读"));
            Reject(Start(true, sample, Input("ONE.txt", new byte[0])), "files");
            Reject(Start(true, Input("invalid.txt", new byte[] { 0xc3, 0x28 })), "file.Text");
            Reject(Start(true, Input("zero.txt", new byte[] { 1, 0, 2 })), "file.Text");
            var illegal = Start(true);
            illegal["desktop"] = "fixture";
            Reject(illegal, "start");
            Reject(Start(true), "files", false); // Missing the extra per-task station SID.
            Reject(new Map { { "op", "reader" }, { "pages", new string[0] }, { "loopbackPort", 0 },
                { "ipv6", false } }, "start", false);
            using (var channel = new AgentChannel(CancellationToken.None, true))
            {
                Expect(channel, Start(false, sample));
                Expect(channel, Write("new.txt", "x"), "file.Denied");
                Expect(channel, Read("one.txt", true), "files");
                var withHandle = Read("one.txt", false);
                withHandle["handle"] = 0;
                Expect(channel, withHandle, "operation");
                Expect(channel, Start(true), "operation");
                if (Expect(channel, Read("ONE.txt", false)) != "只读") throw new InvalidOperationException("Changed read-only snapshot");
                // Dispose without asking the worker to close first.
            }
            Console.WriteLine("PASS: rejected foreign fields, invalid encodings, second start, bad route, missing task SID, read-only write");

            string text = new string('A', FileWire.MaxBytes);
            var body = Wire.Utf8.GetBytes(text);
            var batch = Enumerable.Range(0, FileWire.MaxTotal / body.Length)
                .Select(n => Input("part" + n + ".txt", body)).ToArray();
            Reject(Start(false, batch.Concat(new[] { sample }).ToArray()), "file.Size");
            using (var channel = new AgentChannel(CancellationToken.None, true))
            {
                Expect(channel, Start(true, batch));
                if (Expect(channel, Read("part15.txt", false)) != text) throw new InvalidOperationException("Input truncated");
                Expect(channel, Write("wide.md", new string('测', 90000)), "file.Size");
                for (int i = 0; i < batch.Length; i++) Expect(channel, Write("out" + i + ".txt", text));
                Expect(channel, Write("extra.txt", "x"), "file.Size");
                if (Expect(channel, Read("out15.txt", true)) != text) throw new InvalidOperationException("Output truncated");
                Expect(channel, new Map { { "op", "close" } });
            }
            Console.WriteLine("PASS: independent 4 MiB input/output boundaries, UTF-8 byte limits and exact final result");
        }
    }
}
