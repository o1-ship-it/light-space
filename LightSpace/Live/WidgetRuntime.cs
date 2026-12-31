using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace LightSpace
{
    // The operator chooses a compatible, newly launched application. Neither
    // the extension name/path nor the Qt version is accepted from the model.
    internal static class WidgetRuntime
    {
        private const string Module = "LightSpaceWidgets.dll";

        private static string Hash(int major)
        {
            if (major==5) return WidgetModules.Qt5;
            if (major==6) return WidgetModules.Qt6;
            return "";
        }

        private static bool Regular(string file)
        {
            return File.Exists(file) && (File.GetAttributes(file)&FileAttributes.ReparsePoint)==0;
        }

        // Recognise only the two x64 deployment combinations actually built.
        // Never load application code in the manager to discover a toolkit.
        internal static int Detect(string exe, ApplicationImage image)
        {
            if (image==null || image.Managed || image.Machine!="x64" || CodeDocument.IsCode(exe)) return 0;
            try
            {
                string folder=Path.GetDirectoryName(exe);
                bool mingw=Regular(Path.Combine(folder,"libstdc++-6.dll")) &&
                    Regular(Path.Combine(folder,"libgcc_s_seh-1.dll"));
                int major=mingw ? 6 : 5;
                int min=mingw ? WidgetModules.Minor6 : WidgetModules.Minor5;
                if (Hash(major).Length!=64 || min<=0) return 0;
                foreach (string baseName in new[]{"Core","Gui","Widgets"})
                {
                    string path=Path.Combine(folder,"Qt"+major+baseName+".dll");
                    if (!Regular(path)) return 0;
                    var info=FileVersionInfo.GetVersionInfo(path);
                    if (info.FileMajorPart!=major || info.FileMinorPart<min) return 0;
                }
                return major;
            }
            catch (IOException) { return 0; }
            catch (UnauthorizedAccessException) { return 0; }
            catch (System.ComponentModel.Win32Exception) { return 0; }
        }

        private static string Modules(string root) { return Path.Combine(root,"qt-plugins"); }

        // Under the manager-owned, read-only task root. No existing application
        // folders, machine/user PATH entries, installed plugins or Qt DLLs change.
        internal static void Stage(string root,int major)
        {
            if (Hash(major).Length!=64) throw new LiveFailure("qt_runtime");
            string directory=Path.Combine(Modules(root),"generic");
            if (Directory.Exists(Modules(root))) throw new LiveFailure("scope");
            Directory.CreateDirectory(directory);
            using (var input=Assembly.GetExecutingAssembly().GetManifestResourceStream("LightSpace.Qt"+major+".dll"))
            {
                if (input==null || input.Length<1024 || input.Length>524288 || ApplicationJob.Digest(input)!=Hash(major))
                    throw new LiveFailure("qt_runtime");
                input.Position=0;
                using (var output=new FileStream(Path.Combine(directory,Module),FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    input.CopyTo(output);
            }
        }

        internal static FileStream Pin(string path,int major)
        {
            ApplicationImage app;
            ApplicationChannel.CheckProgram(path,out app);
            if (Hash(major).Length!=64 || Detect(path,app)!=major) throw new LiveFailure("qt_runtime");
            string directory=Path.Combine(Modules(AppDomain.CurrentDomain.BaseDirectory),"generic");
            using (new AuthorizedFolder(directory))
            {
                string dll=Path.Combine(directory,Module);
                if (!Regular(dll)) throw new LiveFailure("qt_runtime");
                var pinned=File.OpenRead(dll);
                try
                {
                    if (pinned.Length<1024 || pinned.Length>524288 || ApplicationJob.Digest(pinned)!=Hash(major))
                        throw new LiveFailure("qt_runtime");
                    return pinned;
                }
                catch { pinned.Dispose(); throw; }
            }
        }

        // Parent process has the dedicated, allowlisted agent environment.
        // Add only the specification of this launch, never mutate the parent.
        internal static string EnvironmentBlock(string desktop, uint agent)
        {
            PrivateStation.VerifyCurrent(desktop);
            if (agent!=DesktopNative.GetCurrentProcessId()) throw new LiveFailure("scope");
            var env=new SortedDictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(DictionaryEntry entry in Environment.GetEnvironmentVariables())
            {
                string key=(string)entry.Key;
                if (!key.StartsWith("QT_",StringComparison.OrdinalIgnoreCase) && !key.Contains("=")) env[key]=(string)entry.Value;
            }
            string folder=Modules(AppDomain.CurrentDomain.BaseDirectory);
            if (folder.IndexOf(';')>=0) throw new LiveFailure("scope");
            env["QT_PLUGIN_PATH"]=folder;
            env["QT_QPA_GENERIC_PLUGINS"]="lightspacewidgets:"+agent.ToString(CultureInfo.InvariantCulture)+
                ":"+desktop.Substring(desktop.Length-32);
            var block=new StringBuilder();
            foreach (var pair in env) block.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
            return block.ToString();
        }
    }
}
