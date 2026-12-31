using System;
using System.IO;
using System.Linq;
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

        private static TextWriter signals;
        private static void Signal(string value)
        {
            signals.WriteLine(value);
            signals.Flush();
        }

        private static int RunLab(Coordinator owner, AccessServer server)
        {
            owner.Start(new Options { Kind = SpaceKind.Lab, Engine = "python", UseAgent = true, Minutes = 5,
                MaterialFormat = "txt", MaterialBytes = Wire.Utf8.GetBytes("模拟延迟 13 ms") });
            var task = owner.State().Space;
            Check(task.IsAgent && server.Available && task.Lab.Latest == null);
            Signal("ready");
            string approval = Console.ReadLine();
            var state = owner.State();
            var scopes = Rights.Read | Rights.Execute | Rights.Write;
            Check(state.Code != null && approval == "approve " + state.Code && !state.Approved &&
                state.Request != null && state.Request.RequireAgent && state.Request.Mode == "lab" &&
                state.Request.Purpose == "实验室接口验收" && state.Request.Requested == scopes && state.Request.Minutes == 2);
            owner.Authorize(state.Code, scopes, false, 2);
            Signal("approved");
            string run = Console.ReadLine();
            var item = task.Lab.Pending;
            // This is a closed fixture, never an approval endpoint for arbitrary source.
            Check(item != null && run == "review " + item.Id && item.Stdin == "6\n" &&
                item.Code == "print('实验结果', int(input()) * 7)" && task.Lab.Latest == null);
            var result = owner.RunProgram(task, item, true);
            Check(result.State == "ok" && result.Output.Trim() == "实验结果 42");
            Signal("ran");
            Check(Console.ReadLine() == "verify lab" && task.Lab.Reports.Length == 1 &&
                task.Lab.Reports[0].Format == "pdf" && task.Lab.Reports[0].Preview.Contains("实验结果 42") &&
                !owner.State().Approved && owner.State().Code == null);
            owner.Stop("独立实验室验收完成");
            Check(owner.State().Space == null && !owner.State().CleanupFailed);
            Signal("finished");
            return 0;
        }

        // A real Windows program, launched by the private fixture only. No
        // screenshot is needed to read back the effect of the control edit.
        private static int RunCharacters(Coordinator owner, AccessServer server)
        {
            owner.Start(new Options { Kind = SpaceKind.Application, Program = ApplicationChannel.CharacterMap,
                UseAgent = true, AllowCanvas = false, Minutes = 5 });
            var task = owner.State().Space;
            int beforeEdit = task.Revision;
            Check(task.IsAgent && task.IsLive && task.Engine == "win32" && server.Available &&
                !owner.State().Approved && task.LastFrame == null);
            Signal("ready");
            string approval = Console.ReadLine();
            var state = owner.State();
            var scopes = Rights.Read | Rights.Interact;
            Check(state.Code != null && approval == "approve " + state.Code && !state.Approved &&
                state.Request != null && state.Request.RequireAgent && state.Request.Mode == "application" &&
                state.Request.Purpose == "字符映射表控件验收" && state.Request.Requested == scopes &&
                state.Request.Minutes == 2 && !state.Request.Single);
            owner.Authorize(state.Code, scopes, false, 2);
            Signal("approved");
            Check(Console.ReadLine() == "verify characters" && !owner.State().Approved && owner.State().Code == null &&
                task.IsAgent && task.Revision == beforeEdit + 1 && task.LastFrame == null &&
                ((string)task.Inspect(0)["text"]).Contains("文档"));
            owner.Stop("字符映射表验收完成");
            Check(owner.State().Space == null && !owner.State().CleanupFailed);
            Signal("finished");
            return 0;
        }

        private static void ApprovePart(Coordinator owner, string mode, string purpose)
        {
            string input = Console.ReadLine();
            var state = owner.State();
            var request = state.Request;
            var rights = Rights.Read | Rights.Interact;
            Check(state.Code!=null && input=="approve "+state.Code && !state.Approved &&
                request!=null && request.RequireAgent && request.Mode==mode && request.Purpose==purpose &&
                request.Requested==rights && request.Minutes==2 && !request.Single);
            owner.Authorize(state.Code,rights,false,2);
            Signal("approved");
        }

        private static int RunCombined(Coordinator apps, AccessServer server, bool deferred)
        {
            // Reverse the startup order used by the UI test. Only these two
            // synthetic tasks can be approved through this redirected fixture.
            var web=server.EnablePair();
            if (deferred)
            {
                Signal("ready");
                var selection=Console.ReadLine();
                Check(web.State().Code!=null && apps.State().Code!=null &&
                    selection=="select "+web.State().Code+" "+apps.State().Code &&
                    web.State().Space==null && apps.State().Space==null);
            }
            apps.Start(new Options { Kind=SpaceKind.Application, Program=ApplicationChannel.Demo,
                UseAgent=true, Minutes=5 });
            web.Start(new Options { Kind=SpaceKind.Browser, Engine="firefox", UseAgent=true, Minutes=5 });
            var browser=web.State().Space;
            var app=apps.State().Space;
            Check(browser.IsAgent && app.IsAgent && app.Id!=browser.Id && server.Available);
            Check(!web.State().Approved && !apps.State().Approved);
            Signal(deferred ? "selected" : "ready");
            ApprovePart(web,"browser","查找杭州书目");
            ApprovePart(apps,"application","填写查到的书名");
            Check(Console.ReadLine()=="verify combined" && !apps.State().Approved && !web.State().Approved &&
                app.LastFrame==null && browser.LastFrame==null && app.Valid && browser.Valid &&
                ((string)app.Inspect(0)["text"]).Contains("「西湖边的手记」") &&
                ((string)browser.Inspect(0)["text"]).Contains("「杭州」的结果 · 1 本"));
            apps.Stop("结束应用");
            Check(!apps.State().CleanupFailed && browser.Valid);
            web.Stop("结束浏览器");
            Check(!web.State().CleanupFailed);
            Signal("finished");
            return 0;
        }

        private static int RunGrant(Coordinator owner)
        {
            Signal("ready");
            string command=Console.ReadLine();
            var state=owner.State();
            var request=state.Request;
            Check(state.Space==null && state.Code!=null && !state.Approved &&
                command=="launch "+state.Code && request.RequireAgent && request.Requested==Rights.Read &&
                request.AppName=="便笺排版实验" && request.Minutes==3);
            var target=AppLibrary.Local.Lookup(request.AppName);
            Thread.Sleep(650);
            owner.Start(target.Launch(request),state.Code);
            var task=owner.State().Space;
            Check(owner.State().Approved && task.IsAgent && task.Valid && task.LastFrame==null);
            Signal("started");
            command=Console.ReadLine();
            var change=owner.State();
            Check(command=="change "+change.Code && change.Code!=state.Code && change.Changing &&
                !change.Approved && change.Space==task && change.Rights==Rights.Read &&
                change.Request.Requested==(Rights.Read|Rights.Interact) && change.Request.Minutes==4);
            Thread.Sleep(650);
            owner.Authorize(change.Code,change.Request.Requested,false);
            Signal("allowed");
            Check(Console.ReadLine()=="verify grant" && owner.State().Code==null && task.Valid &&
                owner.State().Space==task && task.LastFrame==null &&
                ((string)task.Inspect(0)["text"]).Contains("「一次授权后，原任务继续」"));
            owner.Stop("对话追加授权检查结束");
            Check(!owner.State().CleanupFailed);
            Signal("finished");
            return 0;
        }

        private static int RunBackground(Coordinator owner)
        {
            Signal("ready");
            string select=Console.ReadLine();
            var state=owner.State();
            var scope=Rights.Read|Rights.Interact|Rights.View|Rights.Pointer|Rights.Keyboard|Rights.Menu;
            Check(!state.Approved && state.Space==null && state.Code!=null && select=="select "+state.Code &&
                state.Request.Mode=="application" && state.Request.RequireAgent && state.Request.Requested==scope &&
                state.Request.Purpose=="后台窗口和按键联调" && state.Request.Minutes==3 && !state.Request.Single);
            owner.Start(new Options {Kind=SpaceKind.Application,Program=ApplicationChannel.Drawing,
                Minutes=5,UseAgent=true,AllowCanvas=true});
            Check(!owner.State().Approved && owner.State().Space.IsAgent);
            Signal("selected");
            Check(Console.ReadLine()=="approve "+state.Code);
            owner.Authorize(state.Code,scope,false,3);
            Signal("approved");
            string proof=Console.ReadLine();
            state=owner.State();
            var t=state.Space;
            Check(!state.Approved && state.Code==null && t!=null && t.Valid && t.DrawForms && t.IsAgent &&
                t.LastFrame!=null && proof=="verify "+Convert.ToBase64String(DesktopNative.Digest(t.LastFrame.Png)) &&
                ((string)t.Inspect(0)["text"]).Contains("已确认 · 轻境联调"));
            var other=t.AppWindows().Single(w=>Equals(w["primary_process"],true) &&
                ((string)w["title"]).Contains("详情"));
            t.SelectAppWindow((string)other["window_id"]);
            Check(((string)t.Inspect(0)["text"]).Contains("未命名"));
            owner.Stop("后台应用联调结束");
            Check(!owner.State().CleanupFailed);
            Signal("finished");
            return 0;
        }

        internal static int Run(string engine = "note")
        {
            Guid id;
            var root = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            const string prefix = "LightSpace-Codex-";
            if (!Console.IsInputRedirected || !Console.IsOutputRedirected || root.Name != "fixture" ||
                !root.Parent.Name.StartsWith(prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(root.Parent.Name.Substring(prefix.Length), "N", out id)) return 2;

            // Keep the line protocol separate from diagnostic logs such as
            // optional job-lifetime sampling during teardown.
            signals=Console.Out;
            Console.SetOut(Console.Error);
            using (var watchdog = new Timer(delegate { Environment.Exit(51); }, null, 90000, Timeout.Infinite))
            using (var owner = new Coordinator())
            using (var server = new AccessServer(owner))
            {
                if (engine == "grant") return RunGrant(owner);
                if (engine == "background") return RunBackground(owner);
                if (engine == "combined" || engine == "chat") return RunCombined(owner, server, engine == "chat");
                if (engine == "lab") return RunLab(owner, server);
                if (engine == "characters") return RunCharacters(owner, server);
                bool drawing=engine=="drawing";
                bool note = engine == "note", app = engine == "win32" || drawing, agent = note || engine == "firefox" || drawing;
                if (!note && !app && !agent && engine != "chrome" && engine != "edge") return 2;
                string mode = note ? "note" : app ? "application" : "browser";
                owner.Start(note ? new Options { Kind = SpaceKind.Note, UseAgent = true, NoteTitle = "轻境验收",
                    NoteBody = "已准备好", Minutes = 5 } : app ?
                    new Options { Kind = SpaceKind.Application, Program = drawing ? ApplicationChannel.Drawing : ApplicationChannel.Demo,
                        Minutes = 5, UseAgent = drawing, AllowCanvas = drawing } :
                    new Options { Kind = SpaceKind.Browser, Engine = engine, UseAgent = agent, Minutes = 5 });
                Check(owner.State().Space.IsAgent == agent && server.Available && !owner.State().Approved);
                Signal("ready");
                string approval = Console.ReadLine();
                var state = owner.State();
                var request = state.Request;
                var scopes = Rights.Read | Rights.View | (note ? Rights.Write : Rights.Interact) | (drawing ? Rights.Pointer : Rights.None);
                Check(approval != null && state.Code != null && approval == "approve " + state.Code &&
                    !state.Approved && request != null && request.RequireAgent == agent && request.Mode == mode &&
                    request.Purpose == (note ? "独立便笺接口验收" : drawing ? "独立画布接口验收" : "离线控件接口验收") &&
                    request.Requested == scopes && request.Minutes == 2 && request.Single==!drawing);
                owner.Authorize(state.Code, scopes, !drawing, 2);
                Signal("approved");
                string proof = Console.ReadLine();
                state = owner.State();
                Check(!state.Approved && state.Code == null && state.Space != null && state.Space.IsAgent == agent &&
                    (note ? state.Space.Title == "轻境验收" && state.Space.Body == "你好，轻境！" :
                        state.Space.IsLive && state.Space.Engine == (drawing ? "win32" : engine) && state.Space.Revision == 2) &&
                    state.Space.LastFrame != null && proof == "verify " +
                    Convert.ToBase64String(DesktopNative.Digest(state.Space.LastFrame.Png)));
                if (drawing) Check(state.Space.DrawForms && ((string)state.Space.Inspect(0)["text"]).Contains("240, 200"));
                owner.Stop("联调验收完成");
                Check(owner.State().Space == null && !owner.State().CleanupFailed);
                Signal("finished");
            }
            return 0;
        }
    }
}
