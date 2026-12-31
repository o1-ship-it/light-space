// Linked only in the opt-in synthetic build assembled by private_marker.py.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal sealed partial class AgentChannel
    {
        internal Stream FixturePipe { get { return pipe; } }
        internal uint FixturePid { get { return worker.Pid; } }
    }

    // Disposable fixture, compiled only in isolated build. No interactive station handles.
    internal static class RenderProbe
    {
        [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern IntPtr OpenWindowStation(string name, bool inherit, int mask);
        [DllImport("user32.dll",SetLastError=true)] private static extern bool SetProcessWindowStation(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr GetProcessWindowStation();
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("ntdll.dll")] private static extern int NtQueryObject(IntPtr h, int kind, [Out] byte[] data, int cap, out int returned);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool QueryInformationJobObject(IntPtr job, int kind, out uint flags, int size, IntPtr used);
        internal static int Access(IntPtr h)
        {
            var b=new byte[56];
            int actual;
            int result=NtQueryObject(h,0,b,b.Length,out actual);
            if(result!=0 || actual<8)throw new Win32Exception(result);
            return BitConverter.ToInt32(b,4);
        }
        internal static void Worker(Stream pipe, string original)
        {
            string stage="start";
            try{
            PrivateStation.VerifyCurrent(original);
            uint flags;
            using (var identity = WindowsIdentity.GetCurrent())
                if (!String.Equals(Environment.UserName, AgentIdentity.Name, StringComparison.OrdinalIgnoreCase) ||
                    new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator) ||
                    !QueryInformationJobObject(IntPtr.Zero, 4, out flags, 4, IntPtr.Zero) || flags != 255)
                    throw new InvalidOperationException();
            var bits=original.Split('\\');
            if(!original.StartsWith("Service-",StringComparison.OrdinalIgnoreCase)||bits.Length!=2)
                throw new InvalidDataException();
            int requested = int.Parse(Wire.Read(pipe,32));
            if(requested!=0 && requested!=2 && requested!=514)throw new InvalidDataException();
            stage="before";
            int before=Access(GetProcessWindowStation());
            if(requested!=0){
                stage="open"; var copy=OpenWindowStation(bits[0],false,requested);
                if(copy==IntPtr.Zero || Access(copy)!=requested || !SetProcessWindowStation(copy)) throw new Win32Exception();
            }
            stage="after";
            PrivateStation.VerifyCurrent(original);
            int after=Access(GetProcessWindowStation());
            Wire.Write(pipe,Wire.Encode(new Map{{"before",before},{"after",after},{"requested",requested}}),256);
            stage="draw"; Marker.Draw(pipe,bits[1]);
            PrivateStation.VerifyCurrent(original);
            Wire.Write(pipe,"finished",32);
            }catch (Exception e){
              var win=e as Win32Exception;
              Wire.Write(pipe,stage+" "+e.GetType().Name+" "+(win==null?e.HResult:win.NativeErrorCode).ToString("X8"),256);
              throw;
            }
        }
        public static int Main(string[] args)
        {
            if(args.Length!=1 || args[0]!="--fresh-private-marker")return 2;
            try{
#if PRIVATE_EXTENDED
            int[] cases=new[]{0,2,514,514,2,0};
#else
            int[] cases=new[]{0,2,2,0};
#endif
            foreach(int bits in cases)
            using(var actor=new AgentChannel(CancellationToken.None))
            using(var watchdog=new Timer(delegate { actor.Interrupt(); },null,15000,Timeout.Infinite))
            {
                int samples=0,violation=0;
                using(var guard=new Timer(delegate{
                    uint pid;
                    if(DesktopNative.GetWindowThreadProcessId(GetForegroundWindow(),out pid)!=0 && pid==actor.FixturePid)
                        Interlocked.Exchange(ref violation,1);
                    Interlocked.Increment(ref samples);
                },null,0,10)){
                    var source=actor.FixturePipe;
                    Wire.Write(source,bits.ToString(),32);
                    Console.WriteLine(Wire.Read(source,256));
                    for(int i=0;i<2;i++)
                    {
                        string line=Wire.Read(source,2048);
                        if(!line.StartsWith("{"))throw new Exception(line);
                        var trial=Wire.Decode(line);
                        if((int)trial["frame"]!=i || !Equals(trial["control"],true))throw new InvalidDataException();
                        trial.Remove("hwnd");
                        Console.WriteLine(Wire.Encode(trial));
                        Wire.Write(source,i==0?"change":"finish",32);
                    }
                    if(Wire.Read(source,32)!="finished")throw new InvalidDataException();
                }
                Console.WriteLine("foreground observed={0} violations={1}",samples,violation);
                if(samples<1 || violation!=0)throw new InvalidOperationException();
            }
            Console.WriteLine("Workers disposed");
            return 0;
            }catch(Exception ex){Console.WriteLine(ex.GetType().Name+" "+ex.Message); return 1;}
        }
    }
}
