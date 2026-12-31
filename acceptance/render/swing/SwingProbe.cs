// Disposable test build only. No system installation, interactive window
// station, MCP operation, downloaded program, arbitrary command or target.
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal sealed partial class AgentChannel
    {
        internal string StageProof()
        {
            if (!IsValid) throw new InvalidOperationException();
            CopyKit("SwingProbe.jar","SwingProbe.jar",SwingHashes.Archive);
            CopyKit("SwingProof.dll",Path.Combine(AgentFolder.Work,"SwingProof.dll"),SwingHashes.Native);
            return folder.Home;
        }
    }

    internal static class SwingProbe
    {
        [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr h,out uint result);

        private static FileStream Pin(string filename,string expected)
        {
            var data=File.Open(filename,FileMode.Open,FileAccess.Read,FileShare.Read);
            try
            {
                if (ApplicationJob.Digest(data)!=expected) throw new InvalidDataException();
                return data;
            }
            catch { data.Dispose(); throw; }
        }

        internal static void Serve(Stream pipe,string desktop)
        {
            var request=Wire.Decode(Wire.Read(pipe,128));
            AgentProtocol.Keys(request,"op");
            if (!Equals(request["op"],"synthetic_swing")) throw new InvalidDataException();
            PrivateStation.VerifyCurrent(desktop);
            string root=AppDomain.CurrentDomain.BaseDirectory;
            string work=Path.Combine(root,AgentFolder.Work);
            string jvm=Path.Combine(LabSpec.JavaBin(),"java.exe");
            string jar=Path.Combine(root,"SwingProbe.jar");
            uint status;
            string args="-Xms8m -Xmx128m -XX:ActiveProcessorCount=2 -XX:-UsePerfData -Dsun.java2d.d3d=false "+
                "-Djava.util.prefs.PreferencesFactory=lightspace.swingqa.MemorySettings "+
                "-Djavax.accessibility.assistive_technologies=LightSpaceProbe "+
                "-Duser.home=\""+work+"\" -Djava.io.tmpdir=\""+Path.Combine(work,"Temp")+"\" "+
                "-cp \""+jar+"\" lightspace.swingqa.Trial";
            using (var java=Pin(jvm,SwingHashes.Java))
            using (var code=Pin(jar,SwingHashes.Archive))
            using (var native=Pin(Path.Combine(work,"SwingProof.dll"),SwingHashes.Native))
            using (var job=DesktopNative.NewJob())
            {
                var child=DesktopNative.LaunchChild(job,jvm,args,desktop,work,null);
                try
                {
                    if (DesktopNative.WaitForSingleObject(child.process,21000)!=0 ||
                        !GetExitCodeProcess(child.process,out status)) status=500;
                }
                finally { DesktopNative.CloseHandle(child.process); }
            }
            PrivateStation.VerifyCurrent(desktop);
            Wire.Write(pipe,Wire.Encode(new {ok=status==0,exit=status.ToString()}),256);
        }

        private static void Collect(string home,string name,int bound)
        {
            string path=Path.Combine(home,name);
            if (!File.Exists(path)) return;
            var bytes=AuthorizedFolder.SnapshotFile(path,new[]{Path.GetExtension(name).TrimStart('.')},bound);
            var dest=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name);
            using (var stream=File.Open(dest,FileMode.CreateNew,FileAccess.Write))
                stream.Write(bytes,0,bytes.Length);
            Console.WriteLine("Collected {0} bytes of {1}",bytes.Length,name);
        }

        public static int Main(string[] args)
        {
            if (args.Length!=1 || args[0]!="--synthetic-swing") return 2;
            string step="channel";
            try
            {
                bool complete;
                string home;
                using (var agent=new AgentChannel(CancellationToken.None))
                {
                    step="stage";
                    home=agent.StageProof();
                    step="run";
                    var reply=agent.Call(new Map{{"op","synthetic_swing"}},CancellationToken.None);
                    AgentProtocol.Keys(reply,"ok","exit");
                    Console.WriteLine("Synthetic Java exited {0}",reply["exit"]);
                    step="collect";
                    Collect(home,"report.txt",16384);
                    foreach (var name in new[]{"proof-a.png","proof-b.png","proof-new.png"})
                        Collect(home,name,2097152);
                    complete=Equals(reply["ok"],true) && File.Exists(Path.Combine(home,"report.txt"));
                    step="dispose";
                }
                if (Directory.Exists(home)) throw new IOException();
                Console.WriteLine("Private work directory retired");
                return complete?0:1;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Swing fixture failed at {0} ({1})",step,e.GetType().Name);
                return 1;
            }
        }
    }
}
