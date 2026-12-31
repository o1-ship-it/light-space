using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    // A local address book, never a saved grant. No lookup or list API on MCP.
    // Legacy named launches require an independent account. Compatibility needs an explicit proposal.
    internal sealed class AppEntry
    {
        internal readonly string Name, Program, Digest;
        internal readonly bool Draw, Messages, PythonProject;
        internal readonly int Widgets;
        internal AppEntry(string name,string program,string digest=null,bool draw=false,bool messages=false,int widgets=0,bool pythonProject=false)
        {
            Name=name; Program=program; Digest=digest; Draw=draw; Messages=messages; Widgets=widgets; PythonProject=pythonProject;
        }

        internal bool IndependentOnly { get { return Draw || Widgets!=0 || PythonProject; } }

        // The filename scope must be visible before a long installation path.
        internal string Offer(bool independent)
        {
            if (!independent && IndependentOnly) return "仅限独立账户  ·  "+Detail;
            if (independent && CodeDocument.IsCode(Program))
                return (PythonProject ? "main.py 和 input.txt · 运行另审" : "仅 LightSpace.txt")+
                    " · 临时扩展，任务结束清除    "+Program;
            return Detail;
        }

        internal Options Launch(Proposal request)
        {
            if (request==null || request.Mode!="application" || !request.AllowsIdentity(request.RequireAgent) ||
                !request.RequireAgent && (request.ExecutionMode!="current_user" || IndependentOnly) ||
                !String.Equals(Name,request.AppName,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("启动申请与本机应用不匹配。");
            return new Options { Kind=SpaceKind.Application, UseAgent=request.RequireAgent, Program=Program,
                ProgramDigest=Digest, ManagedDrawing=Draw, Widgets=Widgets, PythonProject=PythonProject, FrameworkMessages=Messages && !(request.RequireAgent && CodeDocument.IsCode(Program)),
                // The job can support a later pointer request. Authorization is still
                // checked per grant and frame by the coordinator, never persisted.
                AllowCanvas=!(request.RequireAgent && CodeDocument.IsCode(Program)), Minutes=request.Minutes };
        }

        internal string Detail
        {
            get { return Digest==null ? "轻境预设" : (PythonProject ? "独立账户 · main.py 和 input.txt · 运行另审  " : Draw ? ".NET 绘制  " : Widgets!=0 ? "Qt "+Widgets+" 绘制及对话框  " : "") +
                (Messages ? "消息兼容  " : "") + Program; }
        }
    }

    internal sealed class AppLibrary
    {
        // Portable single-task sessions never load or update the daily application
        // library. The catalog still uses per-user protection, pinned images and
        // the normal on-screen approval. MCP cannot choose an executable path.
        internal static bool IsSessionDirectory(string path)
        {
            const string prefix="LightSpace-Session-";
            string name=new DirectoryInfo(path).Name;
            Guid key;
            return name.StartsWith(prefix,StringComparison.Ordinal) &&
                Guid.TryParseExact(name.Substring(prefix.Length),"N",out key) && key!=Guid.Empty;
        }
        internal static readonly bool Temporary=IsSessionDirectory(AppDomain.CurrentDomain.BaseDirectory);
        internal static readonly AppLibrary Local = new AppLibrary(Temporary ?
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"applications.v1") :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LightSpace","applications.v1"));
        private readonly string file;
        private static readonly AppEntry[] builtIn = {
            new AppEntry("图形工作台",ApplicationChannel.Drawing),
            new AppEntry("字符映射表",ApplicationChannel.CharacterMap),
            new AppEntry("便笺排版实验",ApplicationChannel.Demo)
        };
        private static readonly byte[] entropy=Encoding.UTF8.GetBytes("LightSpace.Applications.v1");
        internal AppLibrary(string path) { file=path; }
        private static bool Same(string a,string b) { return String.Equals(a,b,StringComparison.OrdinalIgnoreCase); }
        internal AppEntry Lookup(string name)
        {
            if (!Operation.ValidAlias(name)) return null;
            var known=builtIn.FirstOrDefault(x=>Same(x.Name,name));
            return known ?? Entries().SingleOrDefault(x=>Same(x.Name,name));
        }

        internal List<AppEntry> Entries()
        {
            var result=new List<AppEntry>();
            if (!File.Exists(file)) return result;
            var info=new FileInfo(file);
            if (info.Length>65536 || (info.Attributes & FileAttributes.ReparsePoint)!=0) throw new InvalidDataException();
            var json=ProtectedData.Unprotect(File.ReadAllBytes(file),entropy,DataProtectionScope.CurrentUser);
            var data=Wire.Decode(Encoding.UTF8.GetString(json));
            foreach (Map row in (object[])data["items"])
            {
                var app=new AppEntry((string)row["name"],(string)row["program"],(string)row["digest"],
                    (bool)row["draw"],(bool)row["messages"],row.ContainsKey("widgets")?(int)row["widgets"]:0,
                    row.ContainsKey("pythonProject") && (bool)row["pythonProject"]);
                Validate(app);
                if (result.Count>=32 || result.Any(x=>Same(x.Name,app.Name))) throw new InvalidDataException();
                result.Add(app);
            }
            return result;
        }

        private static void Validate(AppEntry app)
        {
            if (!Operation.ValidAlias(app.Name) || builtIn.Any(x=>Same(x.Name,app.Name)))
                throw new ArgumentException("名称需为 1 到 40 个字，不能与内置名称重复。");
            if (String.IsNullOrEmpty(app.Program) || app.Program.Length>240 || !Path.IsPathRooted(app.Program) ||
                app.Digest==null || app.Digest.Length!=64 || !app.Digest.All(Uri.IsHexDigit) ||
                app.PythonProject && (app.Draw || app.Messages || app.Widgets!=0 || !CodeDocument.IsCode(app.Program)) ||
                app.Draw && (app.Messages || app.Widgets!=0) || app.Widgets!=0 && app.Widgets!=5 && app.Widgets!=6)
                throw new InvalidDataException("请重新选择并核对程序。");
        }

        internal void Add(AppEntry app)
        {
            Validate(app);
            var items=Entries();
            if (items.Count>=32) throw new InvalidOperationException("应用库最多保存 32 个程序。");
            if (items.Any(x=>Same(x.Name,app.Name))) throw new InvalidOperationException("名称已存在。如需更换，请先移除旧条目。");
            items.Add(app);
            Write(items);
        }

        internal void Remove(string name)
        {
            var items=Entries();
            if (items.RemoveAll(x=>Same(x.Name,name))==1) Write(items);
        }

        private void Write(List<AppEntry> items)
        {
            var data=Wire.Encode(new { items=items.Select(x=>new {name=x.Name,program=x.Program,
                digest=x.Digest,draw=x.Draw,messages=x.Messages,widgets=x.Widgets,pythonProject=x.PythonProject}).ToArray() });
            byte[] bytes=ProtectedData.Protect(Encoding.UTF8.GetBytes(data),entropy,DataProtectionScope.CurrentUser);
            if (bytes.Length>65536) throw new InvalidOperationException("应用库已满。");
            var directory=Directory.CreateDirectory(Path.GetDirectoryName(file));
            if ((directory.Attributes & FileAttributes.ReparsePoint)!=0) throw new IOException("无法核对应用库目录。");
            string tmp=file+"."+Guid.NewGuid().ToString("N");
            try
            {
                using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    stream.Write(bytes,0,bytes.Length);
                if(File.Exists(file)) File.Replace(tmp,file,null);
                else File.Move(tmp,file);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
    }
}
