using System;
using System.Collections;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Text.RegularExpressions;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // For one freshly launched Code.exe in the independent job. No socket,
    // discovery of other processes, script execution or model-supplied commands.
    internal sealed class CodeView : IDisposable
    {
        private readonly AnonymousPipeServerStream commands, replies;
        private readonly DevToolsPipe pipe;
        private readonly string codeDirectory;
        private string boundPage;

        internal CodeView(string image)
        {
            if (!CodeDocument.IsCode(image)) throw new LiveFailure("scope");
            codeDirectory=Path.GetDirectoryName(image).Replace('\\','/');
            commands = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
            try
            {
                replies = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
                pipe = new DevToolsPipe(commands, replies, null);
            }
            catch { Dispose(); throw; }
        }

        internal DesktopNative.Child Launch(Microsoft.Win32.SafeHandles.SafeFileHandle job, string image,
            string args, string desktop, string folder)
        {
            string flags = "--remote-debugging-pipe --remote-debugging-io-pipes=" +
                commands.GetClientHandleAsString() + "," + replies.GetClientHandleAsString() + " ";
            var child = DesktopNative.LaunchChild(job, image, flags + args, desktop, folder, null, commands, replies);
            try
            {
                commands.DisposeLocalCopyOfClientHandle();
                replies.DisposeLocalCopyOfClientHandle();
                return child;
            }
            catch { DesktopNative.CloseHandle(child.process); throw; }
        }

        private const string HostPrefix=@"\A(?:\[(?:Extension Development Host|扩展开发宿主|扩展开发主机)\] )?";
        internal static bool VacantTitle(string title)
        {
            return !String.IsNullOrEmpty(title) && title.Length<160 &&
                Regex.IsMatch(title,HostPrefix+@"Visual Studio Code\z");
        }

        internal static bool MatchTitle(string title,string file)
        {
            if (String.IsNullOrEmpty(title) || title.Length>=160) return false;
            // Only the exact temporary file in a supported development host.
            if (file!=CodeDocument.FileName && !CodeProject.IsFile(file)) return false;
            return Regex.IsMatch(title, HostPrefix+@"(?:● )?" +
                Regex.Escape(file) + @" - Visual Studio Code\z");
        }

        // A versioned Windows installation has one release directory between
        // Code.exe and resources. Never accept a general subdirectory match.
        private static bool SameInstallation(string path,string root,string ending)
        {
            if (String.Equals(path,root+ending,StringComparison.OrdinalIgnoreCase)) return true;
            if (path.Length!=root.Length+11+ending.Length ||
                !path.StartsWith(root+"/",StringComparison.OrdinalIgnoreCase) ||
                !path.EndsWith(ending,StringComparison.OrdinalIgnoreCase)) return false;
            string build=path.Substring(root.Length+1,10);
            if (!Regex.IsMatch(build,@"\A[0-9a-f]{10}\z")) return false;
            try
            {
                var folder=Path.Combine(root.Replace('/',Path.DirectorySeparatorChar),build);
                foreach (string name in new[] { "", "resources", "app", "product.json" })
                {
                    folder=Path.Combine(folder,name);
                    if ((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0) return false;
                }
                using (var stream=File.OpenRead(folder))
                {
                    if (stream.Length<=0 || stream.Length>1024*1024) return false;
                    using (var reader=new StreamReader(stream,Wire.Utf8))
                    {
                        var data=Wire.Decode(reader.ReadToEnd());
                        string revision=Wire.Field(data,"commit") as string;
                        return revision!=null && Regex.IsMatch(revision,@"\A[0-9a-f]{40}\z") &&
                            revision.StartsWith(build,StringComparison.Ordinal);
                    }
                }
            }
            catch (Exception) { return false; }
        }

        // Bind to the unique editor workbench on this pipe and to the same
        // title observed independently on the task's selected native window.
        internal static string SelectPage(IEnumerable targets, string title)
        {
            return SelectPage(targets,title,CodeDocument.FileName);
        }

        internal static string SelectPage(IEnumerable targets,string title,string file,string directory=null)
        {
            if (targets==null || !MatchTitle(title,file)) throw new LiveFailure("code_inactive");
            string found = null;
            int count = 0;
            foreach (object value in targets)
            {
                var item=value as Map;
                if (++count>64 || !(Wire.Field(item,"type") is string)) throw new LiveFailure("code_inactive");
                if (!Equals(item["type"], "page")) continue;
                const string start = "vscode-file://vscode-app/";
                const string end = "/resources/app/out/vs/code/electron-browser/workbench/workbench.html";
                string url=Wire.Field(item,"url") as string, id=Wire.Field(item,"targetId") as string;
                if (found != null || !LiveCommon.IsId(id) || !Equals(Wire.Field(item,"title"),title) ||
                    url == null || !url.StartsWith(start, StringComparison.OrdinalIgnoreCase) ||
                    !url.EndsWith(end, StringComparison.OrdinalIgnoreCase) ||
                    url.IndexOfAny(new[]{'?', '#', '\\', '\0'}) >= 0 || url.Contains("/../"))
                    throw new LiveFailure("code_inactive");
                if (directory!=null && !SameInstallation(Uri.UnescapeDataString(url.Substring(start.Length)),
                    directory,end)) throw new LiveFailure("code_inactive");
                found = id;
            }
            if (found == null) throw new LiveFailure("code_inactive");
            return found;
        }

        private Map Call(Stopwatch elapsed, string method, object args, string session = null)
        {
            int remaining = 6500 - (int)elapsed.ElapsedMilliseconds;
            if (remaining < 1 || !pipe.IsValid) throw new LiveFailure("code_pixels");
            return pipe.Call(method, args, session, CancellationToken.None, remaining);
        }

        private string Workbench(Stopwatch elapsed,string title,string file)
        {
            if (String.IsNullOrEmpty(codeDirectory)) throw new LiveFailure("code_inactive");
            var response=Call(elapsed,"Target.getTargets",new { });
            string page=SelectPage(response["targetInfos"] as IEnumerable,title,file,codeDirectory);
            if (boundPage!=null && boundPage!=page) throw new LiveFailure("code_inactive");
            boundPage=page;
            return page;
        }

        // The image is decoded inside the independent worker. The manager
        // receives bounded RGB stripes through the existing frame protocol.
        internal static Bitmap Decode(byte[] png)
        {
            byte[] header = {137,80,78,71,13,10,26,10,0,0,0,13,73,72,68,82};
            if (png == null || png.Length < 33 || png.Length > 6 * 1024 * 1024) throw new LiveFailure("code_pixels");
            for (int i = 0; i < header.Length; i++)
                if (png[i] != header[i]) throw new LiveFailure("code_pixels");
            int width = System.Net.IPAddress.NetworkToHostOrder(BitConverter.ToInt32(png, 16));
            int height = System.Net.IPAddress.NetworkToHostOrder(BitConverter.ToInt32(png, 20));
            if (width < 100 || height < 100 || !AgentProtocol.FitsFrame(width,height)) throw new LiveFailure("frame_size");
            using (var input = new MemoryStream(png,false))
            using (var image = new Bitmap(input))
            {
                if (image.Width != width || image.Height != height ||
                    !NativeSurface.Painted(image, new Rectangle(Point.Empty,image.Size)))
                    throw new LiveFailure("code_pixels");
                return new Bitmap(image);
            }
        }

        internal Bitmap Capture(NativeSurface app,Action authorize,string file=CodeDocument.FileName)
        {
            try
            {
                string title = app.CheckEditor();
                var elapsed = Stopwatch.StartNew();
                string page = Workbench(elapsed,title,file);
                var attach = Call(elapsed, "Target.attachToTarget", new { targetId = page, flatten = true });
                string session = attach["sessionId"] as string;
                if (!LiveCommon.IsId(session)) throw new LiveFailure("code_pixels");
                Map result;
                try
                {
                    authorize();
                    result = Call(elapsed, "Page.captureScreenshot",
                        new { format = "png", fromSurface = true, captureBeyondViewport = false }, session);
                }
                finally
                {
                    if (pipe.IsValid) Call(elapsed, "Target.detachFromTarget", new { sessionId = session });
                }
                if (Workbench(elapsed,title,file) != page || app.CheckEditor() != title)
                    throw new LiveFailure("code_inactive");
                return Decode(AgentProtocol.Bytes(result["data"], 6 * 1024 * 1024));
            }
            catch (LiveFailure) { throw; }
            catch (Exception) { throw new LiveFailure("code_pixels"); }
        }

        public void Dispose()
        {
            if (commands != null) commands.Dispose();
            if (replies != null) replies.Dispose();
        }
    }
}
