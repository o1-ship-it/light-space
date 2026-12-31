using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // Two fixed documents in the independent editor. No caller-controlled
    // filenames, launch arguments, commands or execution channel.
    internal sealed class CodeProject
    {
        internal const string MainName="main.py", InputName="input.txt";
        private readonly CodeDocument editor;
        private readonly string home;
        internal string Active { get; private set; }
        private int generation, version;
        private bool dirty, closed;
        internal string VisibleFile { get { return closed ? Other(Active) : Active; } }
        private string text="", code="", input="";
        private string edit, command, change;

        internal static bool IsFile(string name) { return name==MainName || name==InputName; }
        private static string Other(string name) { return name==MainName ? InputName : MainName; }
        private static string Title(string name,bool saved)
        {
            return "VS Code · "+name+(saved ? " · 已保存" : " · 未保存");
        }

        internal static void CheckLaunch(string app,bool canvas,bool managed,bool messages,int widgets)
        {
            if (canvas || managed || messages || widgets!=0 || !CodeDocument.IsCode(app))
                throw new LiveFailure("scope");
        }

        // Also check the actual worker desktop. Only the ordinary independent
        // ACL from PrivateStation.NewObject is allowed, never --gui-messages.
        [DllImport("user32.dll")]
        private static extern bool GetUserObjectSecurity(IntPtr handle,ref uint information,
            [Out] byte[] buffer,int size,out int needed);

        internal static void CheckDesktop(SecurityIdentifier user)
        {
            IntPtr desktop=DesktopNative.GetThreadDesktop(DesktopNative.GetCurrentThreadId());
            uint dacl=4;
            byte[] buffer=new byte[4096];
            int used;
            if (desktop==IntPtr.Zero || !GetUserObjectSecurity(desktop,ref dacl,buffer,buffer.Length,out used) ||
                used<=0 || used>buffer.Length) throw new LiveFailure("scope");
            var acl=new RawSecurityDescriptor(buffer,0).DiscretionaryAcl;
            var entry=acl!=null && acl.Count==1 ? acl[0] as CommonAce : null;
            if (entry==null || entry.AceType!=AceType.AccessAllowed || entry.AceFlags!=AceFlags.None ||
                entry.AccessMask!=0x200C7 || !user.Equals(entry.SecurityIdentifier)) throw new LiveFailure("scope");
        }

        internal CodeProject(CodeDocument document,string folder)
        {
            editor=document;
            home=folder;
            Active=MainName;
            using (new AuthorizedFolder(home))
            using (File.Open(Path.Combine(home,MainName),FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using (File.Open(Path.Combine(home,InputName),FileMode.CreateNew,FileAccess.Write,FileShare.None)) {}
        }

        private static string CheckedText(object value)
        {
            string data=AgentProtocol.Text(value,LiveCommon.MaxValue);
            if (!Operation.ProgramText(data,LiveCommon.MaxValue) || data.Replace("\r\n","").Contains("\r") ||
                Wire.Utf8.GetByteCount(data)>8192) throw new LiveFailure("code_verify");
            return data;
        }

        internal static void CheckSnapshot(Map pair)
        {
            AgentProtocol.Keys(pair,"code","stdin");
            CheckedText(pair["code"]);
            CheckedText(pair["stdin"]);
        }

        internal static void CheckWindow(Map[] windows,string title)
        {
            if (windows.Length!=1 || !Equals(windows[0]["selected"],true) || !Equals(windows[0]["enabled"],true) ||
                !Equals(windows[0]["primary_process"],true) || !Equals(windows[0]["dialog"],false) ||
                !Equals(windows[0]["title"],title)) throw new LiveFailure("code_inactive");
        }

        // Each switch and reopen starts another generation even if the active
        // model has the same version number. Reads cannot advance an edit token.
        private Map Send(string op,string value="")
        {
            if (op!="probe" && closed!=(op=="reopen")) throw new LiveFailure("code_inactive");
            bool first=op=="project", selected=op=="switch" || op=="reopen";
            bool read=first || op=="read" || op=="snapshot" || op=="probe";
            var reply=first ? editor.Exchange(new {op},true) :
                editor.Exchange(new {op,active=Active,generation,version,value},read);
            if (op=="snapshot") AgentProtocol.Keys(reply,"ok","active","generation","version","dirty","project");
            else if (op=="close" || op=="probe") AgentProtocol.Keys(reply,"ok","active","generation","version","dirty");
            else AgentProtocol.Keys(reply,"ok","active","generation","version","dirty","text");
            string active=AgentProtocol.Text(reply["active"],16);
            int epoch=AgentProtocol.Number(reply["generation"],1,Int32.MaxValue);
            int actual=AgentProtocol.Number(reply["version"],1,Int32.MaxValue);
            bool modified=AgentProtocol.Flag(reply["dirty"]);
            if (active!=(op=="switch" ? Other(Active) : Active) || epoch!=generation+(first || selected ? 1 : 0) ||
                !first && !selected && (op=="replace" ? actual<version : actual!=version))
                throw new LiveFailure("stale");
            if (op=="snapshot" || op=="probe" || op=="close")
            {
                if (modified!=dirty) throw new LiveFailure("stale");
                if (modified && op!="probe") throw new LiveFailure("code_dirty");
                if (op=="close") closed=true;
                return reply;
            }
            string current=CheckedText(reply["text"]);
            string saved=active==MainName ? code : input;
            if (op=="replace")
            {
                if (current.Replace("\r\n","\n")!=value.Replace("\r\n","\n") ||
                    current!=text && actual==version || !modified && current!=saved)
                    throw new LiveFailure("code_verify");
            }
            else if (op=="save")
            {
                if (modified || current!=text) throw new LiveFailure("code_verify");
                if (active==MainName) code=current;
                else input=current;
            }
            else if (first || selected)
            {
                if (modified || current!=saved) throw new LiveFailure("code_verify");
            }
            else if (current!=text || modified!=dirty) throw new LiveFailure("stale");
            Active=active;
            closed=false;
            generation=epoch;
            version=actual;
            text=current;
            dirty=modified;
            return reply;
        }

        internal void Connect() { Send("project"); }
        internal void Probe() { Send("probe"); }
        internal void Invalidate() { edit=command=change=null; }

        internal Map Inspect()
        {
            Invalidate();
            if (closed)
            {
                Probe();
                string visible=Other(Active);
                command=Guid.NewGuid().ToString("N");
                var restore=new {control_id=command,role="button",action="invoke",name="恢复 "+Active+" 标签页",value=""};
                return new Map {{"site","后台应用"},{"title",Title(visible,true)},{"active_file",visible},{"saved",true},
                    {"other_file",Active},{"other_text",text},{"closed_file",Active},
                    {"text",visible==MainName ? code : input},{"truncated",false},{"nextOffset",null},{"controls",new object[]{restore}}};
            }
            Send("read");
            edit=Guid.NewGuid().ToString("N");
            command=Guid.NewGuid().ToString("N");
            var controls=new object[dirty ? 2 : 3];
            controls[0]=new {control_id=edit,role="textbox",action="set_text",name=Active+" 全文",value=LiveCommon.Clip(text,200)};
            controls[1]=new {control_id=command,role="button",action="invoke",name=(dirty?"保存 ":"重新打开 ")+Active,value=""};
            if (!dirty)
            {
                change=Guid.NewGuid().ToString("N");
                controls[2]=new {control_id=change,role="button",action="invoke",name="切换到 "+Other(Active),value=""};
            }
            // The extension checks both models and both disk copies on read.
            // Seeing the other authorized file never requires switching tabs.
            return new Map {{"site","后台应用"},{"title",Title(Active,!dirty)},{"active_file",Active},{"saved",!dirty},
                {"other_file",Other(Active)},{"other_text",Active==MainName ? input : code},
                {"text",text},{"truncated",false},{"nextOffset",null},{"controls",controls}};
        }

        internal static void CheckPage(Map page)
        {
            bool interrupted=page.ContainsKey("closed_file");
            if (interrupted)
                AgentProtocol.Keys(page,"site","title","text","nextOffset","truncated","controls","active_file","saved",
                    "other_file","other_text","closed_file");
            else AgentProtocol.Keys(page,"site","title","text","nextOffset","truncated","controls","active_file","saved","other_file","other_text");
            string active=AgentProtocol.Text(page["active_file"],16), content=CheckedText(page["text"]);
            bool saved=AgentProtocol.Flag(page["saved"]);
            var rows=AgentProtocol.Items(page["controls"],3);
            CheckedText(page["other_text"]);
            AgentProtocol.Check(IsFile(active) && Equals(page["other_file"],Other(active)) && Equals(page["site"],"后台应用") && Equals(page["title"],Title(active,saved)) &&
                page["nextOffset"]==null && Equals(page["truncated"],false) && rows.Length==(interrupted ? 1 : saved ? 3 : 2));
            if (interrupted)
            {
                var restore=rows[0] as Map;
                AgentProtocol.Keys(restore,"control_id","role","action","name","value");
                AgentProtocol.Check(saved && Equals(page["closed_file"],Other(active)) &&
                    LiveCommon.IsId(restore["control_id"] as string) && Equals(restore["name"],"恢复 "+Other(active)+" 标签页") &&
                    Equals(restore["role"],"button") && Equals(restore["action"],"invoke") && Equals(restore["value"],""));
                return;
            }
            var ids=new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i=0;i<rows.Length;i++)
            {
                var row=rows[i] as Map;
                AgentProtocol.Keys(row,"control_id","role","action","name","value");
                string name=i==0 ? active+" 全文" : i==1 ? (saved?"重新打开 ":"保存 ")+active : "切换到 "+Other(active);
                AgentProtocol.Check(LiveCommon.IsId(row["control_id"] as string) && ids.Add((string)row["control_id"]) &&
                    Equals(row["name"],name) && Equals(row["role"],i==0?"textbox":"button") &&
                    Equals(row["action"],i==0?"set_text":"invoke") && Equals(row["value"],i==0?LiveCommon.Clip(content,200):""));
            }
        }

        internal void Act(string id,string action,string value,NativeSurface app)
        {
            string op=closed ? (action=="invoke" && id==command ? "restore" : null) :
                action=="set_text" && id==edit ? "replace" :
                action=="invoke" && id==command ? (dirty?"save":"reopen") :
                action=="invoke" && id==change && !dirty ? "switch" : null;
            Invalidate();
            if (op==null || !LiveCommon.IsId(id)) throw new LiveFailure("stale");
            if (op=="replace") CheckedText(value);
            app.Confirm();
            if (op=="restore")
            {
                // Explicitly requested with a new ID. The extension checks
                // the surviving tab and both disk copies before any change.
                Send("reopen");
            }
            else if (op=="reopen")
            {
                Send("close");
                try
                {
                    // A clean close must reveal the other approved tab. On
                    // denial a fresh inspection must precede explicit recovery.
                    app.CheckEditor();
                    app.Confirm();
                    Send("reopen");
                }
                catch (Exception) { throw new LiveFailure("partial"); }
            }
            else Send(op,value);
            app.CheckEditor();
        }

        private static string ReadExact(FileStream file,int size)
        {
            if (file.Length!=size || size<0 || size>8192) throw new LiveFailure("code_verify");
            var data=new byte[size];
            int offset=0;
            while (offset<size)
            {
                int n=file.Read(data,offset,size-offset);
                if (n<=0) throw new LiveFailure("code_verify");
                offset+=n;
            }
            if (file.ReadByte()!=-1) throw new LiveFailure("code_verify");
            return CheckedText(Wire.Utf8.GetString(data));
        }

        internal Map Snapshot(NativeSurface app,Action confirmDelivery)
        {
            if (closed) throw new LiveFailure("code_inactive");
            if (dirty) throw new LiveFailure("code_dirty");
            try
            {
                int mainLength,inputLength;
                // Both verified handles deny writes and renames before either
                // read, through the model check and the delivery decision.
                using (var folder=new AuthorizedFolder(home))
                using (var main=folder.OpenProjectFile(false,out mainLength))
                using (var stdin=folder.OpenProjectFile(true,out inputLength))
                using (var source=new FileStream(main,FileAccess.Read))
                using (var sample=new FileStream(stdin,FileAccess.Read))
                {
                    string savedCode=ReadExact(source,mainLength), savedInput=ReadExact(sample,inputLength);
                    if (savedCode!=code || savedInput!=input) throw new LiveFailure("code_verify");
                    var pair=Send("snapshot")["project"] as Map;
                    CheckSnapshot(pair);
                    if (!Equals(pair["code"],savedCode) || !Equals(pair["stdin"],savedInput))
                        throw new LiveFailure("code_verify");
                    app.CheckEditor();
                    confirmDelivery();
                    return new Map {{"code",savedCode},{"stdin",savedInput}};
                }
            }
            catch (LiveFailure) { throw; }
            catch (Exception) { throw new LiveFailure("code_verify"); }
        }
    }
}
