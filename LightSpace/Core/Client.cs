using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // Used by the optional human-operated test client. It exercises the production stdio connector.
    internal sealed class Client : IDisposable
    {
        private readonly Process process;
        private int id;
        private int disposed;
        internal string Instructions { get; private set; }
        internal int ToolCount { get; private set; }

        internal Client()
        {
            var start = new ProcessStartInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "LightSpace.Mcp.exe"), "mcp")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, StandardOutputEncoding = Wire.Utf8
            };
            process = Process.Start(start);
            try
            {
                var hello=Call("initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "lightspace-local-test", version = "1" } });
                Instructions=Wire.Field(hello,"instructions") as string;
                Send(new { jsonrpc = "2.0", method = "notifications/initialized" });
                ToolCount = ((object[])Call("tools/list", new { })["tools"]).Length;
            }
            catch { Dispose(); throw; }
        }

        private void Send(object request)
        {
            byte[] data = Wire.Utf8.GetBytes(Wire.Encode(request) + "\n");
            process.StandardInput.BaseStream.Write(data, 0, data.Length);
            process.StandardInput.BaseStream.Flush();
        }

        internal Map Call(string method, object parameters)
        {
            using (var deadline = new Timer(delegate { try { process.Kill(); } catch (InvalidOperationException) { } }, null, 45000, Timeout.Infinite))
            {
                Send(new { jsonrpc = "2.0", id = ++id, method, @params = parameters });
                string line = process.StandardOutput.ReadLine();
                var response = line == null ? null : Wire.Decode(line);
                if (!Equals(Wire.Field(response, "id"), id)) throw new IOException("连接器未返回预期响应。");
                if (response.ContainsKey("error")) throw new ArgumentException("请求参数无效。");
                return (Map)response["result"];
            }
        }

        internal Map Raw(string name, object arguments)
        {
            return Call("tools/call", new { name, arguments });
        }

        internal Map Tool(string name, object arguments)
        {
            var result = Raw(name, arguments);
            object[] contents = (object[])result["content"];
            string text = (string)((Map)contents[0])["text"];
            if (Equals(Wire.Field(result, "isError"), true)) throw new InvalidOperationException(text);
            Map value = Wire.Decode(text);
            if (contents.Length > 1) value["png"] = Convert.FromBase64String((string)((Map)contents[1])["data"]);
            return value;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            try
            {
                process.StandardInput.Close();
                if (!process.WaitForExit(800)) process.Kill();
            }
            catch (IOException) { }
            finally { process.Dispose(); }
        }
    }
}
