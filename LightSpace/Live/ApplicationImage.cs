using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Xml;

namespace LightSpace
{
    // Display only facts from the selected image. Never run it for detection,
    // resolve its dependencies, or invoke a shell, installer or UAC verb.
    internal sealed class ApplicationImage
    {
        internal string Machine, Level, Refusal, Fingerprint;
        internal bool Managed;
        internal int Widgets;

        internal string Description
        {
            get
            {
                return Machine + " · " + (Level == "asInvoker" ? "随调用者权限" :
                    Level == "highestAvailable" ? "请求可用最高权限" :
                    Level == "requireAdministrator" ? "需要管理员权限" : "未声明运行权限")
                    + (Managed ? " · 可尝试 .NET 绘制" : Widgets!=0 ? " · 可选 Qt "+Widgets+" 绘制扩展" : "");
            }
        }

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern IntPtr LoadLibraryEx(string file, IntPtr reserved, uint flags);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern IntPtr FindResource(IntPtr module, IntPtr name, IntPtr type);
        [DllImport("kernel32.dll")] private static extern uint SizeofResource(IntPtr module, IntPtr resource);
        [DllImport("kernel32.dll")] private static extern IntPtr LoadResource(IntPtr module, IntPtr resource);
        [DllImport("kernel32.dll")] private static extern IntPtr LockResource(IntPtr resource);
        [DllImport("kernel32.dll")] private static extern bool FreeLibrary(IntPtr module);

        private void ReadManifest(string path)
        {
            // Map resources as data. No entry point, import resolution or DllMain.
            const uint imageResource=0x20, exclusiveData=0x40;
            IntPtr module=LoadLibraryEx(path,IntPtr.Zero,imageResource | exclusiveData);
            if (module==IntPtr.Zero) throw new LiveFailure("manifest");
            try
            {
                var resource=FindResource(module,new IntPtr(1),new IntPtr(24)); // CREATEPROCESS_MANIFEST_RESOURCE_ID
                if (resource==IntPtr.Zero)
                {
                    int error=Marshal.GetLastWin32Error();
                    if (error==1812 || error==1813 || error==1814) return;
                    throw new LiveFailure("manifest");
                }
                uint size=SizeofResource(module,resource);
                if (size==0 || size>524288) throw new LiveFailure("manifest");
                var bytes=new byte[size];
                var data=LockResource(LoadResource(module,resource));
                if (data==IntPtr.Zero) throw new LiveFailure("manifest");
                Marshal.Copy(data,bytes,0,bytes.Length);
                using(var input=new MemoryStream(bytes,false))
                using(var xml=XmlReader.Create(input,new XmlReaderSettings {
                    DtdProcessing=DtdProcessing.Prohibit, XmlResolver=null, MaxCharactersInDocument=524288 }))
                {
                    while(xml.Read())
                    {
                        if (xml.NodeType!=XmlNodeType.Element || xml.LocalName!="requestedExecutionLevel") continue;
                        if (Level!=null) throw new LiveFailure("manifest");
                        Level=xml.GetAttribute("level");
                        string access=xml.GetAttribute("uiAccess");
                        if (Level=="requireAdministrator") Refusal="elevation";
                        else if (Level!="asInvoker" && Level!="highestAvailable") Refusal="manifest";
                        else if (access!=null && !String.Equals(access,"false",StringComparison.OrdinalIgnoreCase) && access!="0")
                            Refusal="ui_access";
                    }
                }
            }
            catch(XmlException) { throw new LiveFailure("manifest"); }
            finally { FreeLibrary(module); }
        }

        internal static ApplicationImage Read(string path, BinaryReader input)
        {
            var stream=input.BaseStream;
            if (stream.Length<256 || input.ReadUInt16()!=0x5a4d) throw new LiveFailure("unsupported");
            stream.Position=0x3c;
            long start=input.ReadInt32();
            if (start<64 || start>stream.Length-128) throw new LiveFailure("unsupported");
            stream.Position=start;
            if (input.ReadUInt32()!=0x4550) throw new LiveFailure("unsupported");
            int machine=input.ReadUInt16();
            if (machine!=0x8664 && machine!=0x14c) throw new LiveFailure("unsupported");
            stream.Position=start+20;
            int size=input.ReadUInt16();
            if (size<70 || start+24+size>stream.Length || (input.ReadUInt16()&0x2000)!=0)
                throw new LiveFailure("unsupported");
            bool x64=machine==0x8664;
            if (input.ReadUInt16()!=(x64 ? 0x20b : 0x10b)) throw new LiveFailure("unsupported");
            stream.Position=start+24+68;
            if (input.ReadUInt16()!=2) throw new LiveFailure("unsupported"); // Windows GUI
            var info=new ApplicationImage { Machine=x64 ? "x64" : "x86" };
            info.ReadManifest(path);
            int directory=x64 ? 112 : 96;
            if (info.Refusal!=null || size<directory+15*8) return info;
            stream.Position=start+24+directory-4;
            if (input.ReadUInt32()<15) return info;
            stream.Position=start+24+directory+14*8;
            if (input.ReadUInt32()==0 || input.ReadUInt32()<72) return info;
            try
            {
                var arch=AssemblyName.GetAssemblyName(path).ProcessorArchitecture;
                if (arch==ProcessorArchitecture.MSIL) info.Machine="AnyCPU";
                info.Managed=arch==ProcessorArchitecture.MSIL || arch==ProcessorArchitecture.Amd64;
            }
            catch(BadImageFormatException) { }
            catch(FileLoadException) { }
            return info;
        }
    }
}
