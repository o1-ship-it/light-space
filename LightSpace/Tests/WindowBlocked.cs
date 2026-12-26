using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace LightSpace
{
    // Block after the real worker has placed a frame in the shared section.
    // This deliberately unresponsive wrapper exists only in a fresh test build.
    internal static class WindowBlocked
    {
        private static int Main(string[] args)
        {
            int result = WindowWorker.Main(args);
            if (result != 0) return result;
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "blocked.pid");
            using (var self = Process.GetCurrentProcess())
            using (var file = new StreamWriter(new FileStream(path + ".tmp", FileMode.CreateNew, FileAccess.Write)))
                file.Write(self.Id);
            File.Move(path + ".tmp", path);
            Thread.Sleep(20000);
            return 0;
        }
    }
}
