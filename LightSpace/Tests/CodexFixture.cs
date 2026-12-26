using System;
using System.IO;
using System.Threading;

namespace LightSpace
{
    // Linked only in the test target. A separate temporary package and Codex
    // profile keep this synthetic approval out of the actual manager's pipe.
    internal static class CodexFixture
    {
        private static void Check(bool ok)
        {
            if (!ok) throw new InvalidOperationException("Codex fixture contract failed.");
        }

        private static void Signal(string value)
        {
            Console.WriteLine(value);
            Console.Out.Flush();
        }

        internal static int Run(string engine = "note")
        {
            Guid id;
            var root = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            const string prefix = "LightSpace-Codex-";
            if (!Console.IsInputRedirected || !Console.IsOutputRedirected || root.Name != "fixture" ||
                !root.Parent.Name.StartsWith(prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(root.Parent.Name.Substring(prefix.Length), "N", out id)) return 2;

            using (var watchdog = new Timer(delegate { Environment.Exit(51); }, null, 90000, Timeout.Infinite))
            using (var owner = new Coordinator())
            using (var server = new AccessServer(owner))
            {
                bool note = engine == "note", app = engine == "win32", agent = note || engine == "firefox";
                if (!note && !app && !agent && engine != "chrome" && engine != "edge") return 2;
                string mode = note ? "note" : app ? "application" : "browser";
                owner.Start(note ? new Options { Kind = SpaceKind.Note, UseAgent = true, NoteTitle = "轻境验收",
                    NoteBody = "已准备好", Minutes = 5 } : app ?
                    new Options { Kind = SpaceKind.Application, Program = ApplicationChannel.Demo, Minutes = 5 } :
                    new Options { Kind = SpaceKind.Browser, Engine = engine, UseAgent = agent, Minutes = 5 });
                Check(owner.State().Space.IsAgent == agent && server.Available && !owner.State().Approved);
                Signal("ready");
                string approval = Console.ReadLine();
                var state = owner.State();
                var request = state.Request;
                var scopes = Rights.Read | Rights.View | (note ? Rights.Write : Rights.Interact);
                Check(approval != null && state.Code != null && approval == "approve " + state.Code &&
                    !state.Approved && request != null && request.RequireAgent == agent && request.Mode == mode &&
                    request.Purpose == (note ? "独立便笺接口验收" : "离线控件接口验收") &&
                    request.Requested == scopes && request.Minutes == 2 && request.Single);
                owner.Authorize(state.Code, scopes, true, 2);
                Signal("approved");
                string proof = Console.ReadLine();
                state = owner.State();
                Check(!state.Approved && state.Code == null && state.Space != null && state.Space.IsAgent == agent &&
                    (note ? state.Space.Title == "轻境验收" && state.Space.Body == "你好，轻境！" :
                        state.Space.IsLive && state.Space.Engine == engine && state.Space.Revision == 2) &&
                    state.Space.LastFrame != null && proof == "verify " +
                    Convert.ToBase64String(DesktopNative.Digest(state.Space.LastFrame.Png)));
                owner.Stop("联调验收完成");
                Check(owner.State().Space == null && !owner.State().CleanupFailed);
                Signal("finished");
            }
            return 0;
        }
    }
}
