using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // Fixed document adapter. The task directory, document and extension are
    // chosen before launch. The model cannot supply a path, URI or command.
    internal sealed class CodeDocument : IDisposable
    {
        internal const string FileName="LightSpace.txt";
        private readonly NamedPipeServerStream pipe;
        private readonly ApplicationJob job;
        internal readonly CodeView View;
        internal readonly CodeProject Project;
        internal string ActiveFile { get { return Project==null ? FileName : Project.VisibleFile; } }
        private readonly IAsyncResult waiting;
        private uint writer;
        private string edit, command;
        private bool dirty;
        private int version;
        private string saved="", current="";
        internal bool Closed { get; private set; }
        internal bool Reopening { get; private set; }

        internal static bool IsCode(string path)
        {
            return !String.IsNullOrEmpty(path) && Path.IsPathRooted(path) &&
                String.Equals(Path.GetFileName(path),"Code.exe",StringComparison.OrdinalIgnoreCase);
        }

        internal static void Install(string root)
        {
            var folder=Directory.CreateDirectory(Path.Combine(root,"document")).FullName;
            var manifest=Wire.Encode(new { name="lightspace-document",publisher="lightspace",version="0.1.0",
                engines=new {vscode="^1.75.0"},main="./index.js",activationEvents=new[]{"*"},
                capabilities=new { untrustedWorkspaces=new {supported=true} } });
            File.WriteAllText(Path.Combine(folder,"package.json"),manifest,Wire.Utf8);
            using (var src=Assembly.GetExecutingAssembly().GetManifestResourceStream("LightSpace.Document.js"))
            using (var dst=new FileStream(Path.Combine(folder,"index.js"),FileMode.CreateNew,FileAccess.Write))
                src.CopyTo(dst);
#if LIGHTSPACE_CHECKS
            PermissionTests.TestReopenFailures(folder);
#endif
        }

        internal CodeDocument(ApplicationJob application,string sid,out string args,bool pythonProject=false,string image=null)
        {
            job=application;
            var root=new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            var home=Path.Combine(root.FullName,AgentFolder.Work);
            if (pythonProject) Project=new CodeProject(this,home);
            var doc=Path.Combine(home,ActiveFile);
            if (Project==null) using (File.Open(doc,FileMode.CreateNew,FileAccess.Write)) {}
            var profile=Path.Combine(home,"code-profile");
            var settings=Directory.CreateDirectory(Path.Combine(profile,"User")).FullName;
            var config=new Map {
                {"workbench.startupEditor","none"},{"files.autoSave","off"},{"telemetry.telemetryLevel","off"},
                {"chat.disableAIFeatures",true},{"chat.agentHost.enabled",false},{"update.mode","none"},{"extensions.autoUpdate",false},{"files.eol","\n"} };
            if (Project!=null)
            {
                config["files.encoding"]="utf8";
                config["files.autoGuessEncoding"]=false;
                config["workbench.editor.enablePreview"]=false;
                config["files.associations"]=new Map { {CodeProject.MainName,"python"}, {CodeProject.InputName,"plaintext"} };
                config["window.title"]="${dirty}${activeEditorShort} - ${appName}";
            }
            File.WriteAllText(Path.Combine(settings,"settings.json"),Wire.Encode(config),Wire.Utf8);
            args="--new-window --disable-extensions --disable-telemetry --disable-updates --disable-gpu "+
                "--disable-background-networking --disable-crash-reporter --force-renderer-accessibility "+
                "--host-resolver-rules=\"MAP * ~NOTFOUND\" --proxy-server=http://127.0.0.1:1 "+
                "--user-data-dir=\""+profile+"\" --extensions-dir=\""+Path.Combine(home,"extensions")+"\" "+
                "--extensionDevelopmentPath=\""+Path.Combine(root.FullName,"document")+"\" \""+doc+"\"";
            var id=root.Name.Substring("LightSpace-Task-".Length);
            if (!LiveCommon.IsId(id)) throw new LiveFailure("scope");
            pipe=LocalPipe.Listen("LightSpace.Code."+id,"D:P(A;;GA;;;"+sid+")");
            try
            {
                waiting=pipe.BeginWaitForConnection(null,null);
                View=new CodeView(image);
            }
            catch { pipe.Dispose(); throw; }
        }

        internal void Connect()
        {
            if (!waiting.AsyncWaitHandle.WaitOne(16500)) throw new LiveFailure("code_connect");
            pipe.EndWaitForConnection(waiting);
            if (!DesktopNative.GetNamedPipeClientProcessId(pipe.SafePipeHandle,out writer) || !job.Own(writer))
                throw new LiveFailure("scope");
            if (Project==null) Read("read","");
            else Project.Connect();
        }

        internal Map Exchange(object request,bool read)
        {
            if (!job.Own(writer)) throw new LiveFailure("code_connect");
            try
            {
                using (var timeout=new Timer(_=>pipe.Dispose(),null,6000,Timeout.Infinite))
                {
                    Wire.Write(pipe,Wire.Encode(request),32768);
                    var reply=Wire.Decode(Wire.Read(pipe,32768));
                    if (!Equals(Wire.Field(reply,"ok"),true))
                    {
                        AgentProtocol.Keys(reply,"ok","reason");
                        AgentProtocol.Check(Equals(reply["ok"],false));
                        string reason=AgentProtocol.Text(reply["reason"],16);
                        throw new LiveFailure(reason=="stale"?"stale":reason=="inactive"?"code_inactive":
                            reason=="partial"?"partial":reason=="close"?"code_close":reason=="verify" || reason=="file"?"code_verify":
                            reason=="dirty" && Project!=null?"code_dirty":"code_edit");
                    }
                    if (!job.Own(writer)) throw new LiveFailure("code_connect");
                    return reply;
                }
            }
            catch (LiveFailure) { throw; }
            catch (Exception) { throw new LiveFailure(read?"code_connect":"partial"); }
        }

        private string Read(string op,string value)
        {
            if (Closed!=(op=="vacant" || op=="reopen")) throw new LiveFailure("code_inactive");
            if (op=="reopen") Reopening=true;
            var reply=Exchange(new { op,version,value },op=="read" || op=="vacant");
            bool stillClosed=false;
            if (op=="vacant")
            {
                AgentProtocol.Keys(reply,"ok","text","version","dirty","closed");
                stillClosed=AgentProtocol.Flag(reply["closed"]);
                if (!stillClosed && !Reopening) throw new LiveFailure("code_verify");
            }
            else AgentProtocol.Keys(reply,"ok","text","version","dirty");
            string text=AgentProtocol.Text(reply["text"],4000);
            bool modified=AgentProtocol.Flag(reply["dirty"]);
            int next=AgentProtocol.Number(reply["version"],1,Int32.MaxValue);
            bool restored=op=="reopen" || op=="vacant" && !stillClosed;
            if (!restored && version!=0 && (op=="replace" ? next<version : next!=version))
                throw new LiveFailure("stale");
            if (op=="replace")
            {
                if (text.Replace("\r\n","\n")!=value.Replace("\r\n","\n") ||
                    text!=current && next==version || !modified && text!=saved)
                    throw new LiveFailure("code_verify");
            }
            else if (op=="save")
            {
                if (modified || text!=current) throw new LiveFailure("code_verify");
                saved=text;
            }
            else if (text!=current || op=="read" && dirty!=modified ||
                op!="read" && (modified || text!=saved)) throw new LiveFailure("code_verify");
            current=text;
            version=next;
            dirty=modified;
            Closed=op=="close" || stillClosed;
            if (!Closed) Reopening=false;
            return text;
        }

        internal void Invalidate()
        {
            edit=command=null;
            if (Project!=null) Project.Invalidate();
        }

        internal Map Inspect(int offset)
        {
            Invalidate();
            if (offset!=0) throw new LiveFailure("scope");
            if (Project!=null) return Project.Inspect();
            if (Closed) Read("vacant","");
            if (Closed)
            {
                command=Guid.NewGuid().ToString("N");
                return new Map {{"site","后台应用"},{"title","VS Code · "+FileName+" · 已保存，标签页已关闭"},
                    {"text",current},{"truncated",false},{"nextOffset",null},{"controls",new object[]{
                        new {control_id=command,role="button",action="invoke",name="恢复 "+FileName+" 标签页",value=""}
                    }}};
            }
            string text=Read("read","");
            edit=Guid.NewGuid().ToString("N");
            command=Guid.NewGuid().ToString("N");
            return new Map {{"site","后台应用"},{"title","VS Code · "+FileName+(dirty?" · 未保存":" · 已保存")},
                {"text",text},{"truncated",false},{"nextOffset",null},{"controls",new object[]{
                    new {control_id=edit,role="textbox",action="set_text",name="临时文档全文",value=LiveCommon.Clip(text,200)},
                    new {control_id=command,role="button",action="invoke",name=dirty?"保存临时文档":"重新打开临时文档",value=""}
                }}};
        }

        internal void Act(string id,string action,string value,NativeSurface app)
        {
            if (Project!=null) { Project.Act(id,action,value,app); return; }
            Action confirm=app.Confirm;
            string op=Closed ? (action=="invoke" && id==command ? "restore" : null) :
                action=="set_text" && id==edit ? "replace" :
                action=="invoke" && id==command ? (dirty?"save":"reopen") : null;
            Invalidate();
            if (op==null || !LiveCommon.IsId(id)) throw new LiveFailure("stale");
            confirm();
            app.CheckEditor();
            if (op=="reopen")
            {
                Read("close","");
                try
                {
                    app.CheckEditor();
                    confirm();
                    app.CheckEditor();
                    Read("reopen","");
                }
                catch (Exception) { throw new LiveFailure("partial"); }
            }
            else Read(op=="restore" ? "reopen" : op,value);
            app.CheckEditor();
        }

        internal System.Drawing.Bitmap Capture(NativeSurface app,Action authorize)
        {
            if (Closed || !job.Own(writer)) throw new LiveFailure("code_inactive");
            if (Project==null) return View.Capture(app,authorize);
            Project.Probe();
            var frame=View.Capture(app,authorize,ActiveFile);
            try
            {
                Project.Probe();
                return frame;
            }
            catch { frame.Dispose(); throw; }
        }

        public void Dispose() { try { pipe.Dispose(); } finally { View.Dispose(); } }
    }

    internal sealed partial class NativeSurface
    {
        private void CheckEditorWindow()
        {
            try { Check(); }
            catch (LiveFailure) { throw new LiveFailure("code_inactive"); }
            uint pid;
            if (application.Editor==null || !IsWindowEnabled(window) ||
                DesktopNative.GetWindowThreadProcessId(window,out pid)==0 || pid!=application.PrimaryPid)
                throw new LiveFailure("code_inactive");
            var list=TopWindows();
            if (list.Count!=1 || list[0]!=window) throw new LiveFailure("code_inactive");
        }

        internal string CheckEditor(bool inspecting=false)
        {
            var clock=Stopwatch.StartNew();
            do
            {
                CheckEditorWindow();
                string title=TextOf(window,160);
                var editor=application.Editor;
                if (editor.Closed && CodeView.VacantTitle(title)) return title;
                if ((!editor.Closed || inspecting && editor.Reopening) &&
                    CodeView.MatchTitle(title,editor.ActiveFile)) return title;
                Thread.Sleep(80);
            } while (clock.ElapsedMilliseconds<2500);
            throw new LiveFailure("code_inactive");
        }
    }
}
