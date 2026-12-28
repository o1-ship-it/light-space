using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LightSpace
{
    // Test-only fixed Python entry point. No shell, arbitrary script argument,
    // network connection or fallback desktop. This file is not in a release.
    internal static class FixtureQt
    {
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern bool GetUserObjectInformation(IntPtr h,int i,StringBuilder text,int size,out int used);
        [DllImport("python313.dll",CallingConvention=CallingConvention.Cdecl)]
        private static extern int Py_Main(int count,IntPtr args);

        [STAThread]
        private static int Main(string[] args)
        {
            string diagnostic=Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "work", "qt-fixture.txt");
            try
            {
                int used;
                Guid id;
                var name=new StringBuilder(128);
                var h=DesktopNative.GetThreadDesktop(DesktopNative.GetCurrentThreadId());
                if (args.Length!=0 || h==IntPtr.Zero || !GetUserObjectInformation(h,2,name,name.Capacity*2,out used)) return 2;
                string prefix=name.ToString().StartsWith("LightSpace_App_",StringComparison.Ordinal) ? "LightSpace_App_" : "LightSpace_";
                if (!name.ToString().StartsWith(prefix,StringComparison.Ordinal) ||
                    !Guid.TryParseExact(name.ToString().Substring(prefix.Length),"N",out id)) return 2;
                DesktopNative.VerifyDesktop(name.ToString());
                DesktopNative.SetProcessDPIAware();
                string root=AppDomain.CurrentDomain.BaseDirectory;
                string[] argv={Path.Combine(root,"FixtureQt.exe"),"-I","-B",Path.Combine(root,"QtDrawing.py")};
                IntPtr raw=Marshal.AllocHGlobal(IntPtr.Size*(argv.Length+1));
                var strings=Array.ConvertAll(argv,Marshal.StringToHGlobalUni);
                try
                {
                    for(int i=0;i<argv.Length;i++) Marshal.WriteIntPtr(raw,IntPtr.Size*i,strings[i]);
                    Marshal.WriteIntPtr(raw,IntPtr.Size*argv.Length,IntPtr.Zero);
                    File.AppendAllText(diagnostic,"Python entry\n");
                    int result=Py_Main(argv.Length,raw);
                    File.AppendAllText(diagnostic,"Exit "+result+"\n");
                    return result;
                }
                finally
                {
                    foreach(var value in strings) Marshal.FreeHGlobal(value);
                    Marshal.FreeHGlobal(raw);
                }
            }
            catch(Exception ex) { try { File.AppendAllText(diagnostic,ex.GetType().Name); } catch {} return 3; }
        }
    }
}
