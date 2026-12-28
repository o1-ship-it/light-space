using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LightSpace
{
    internal static class LocalPipe
    {
        internal static readonly string Name = MakeName();

        private static string MakeName()
        {
            using (var identity = WindowsIdentity.GetCurrent())
            using (var process = Process.GetCurrentProcess())
            using (var hash = SHA256.Create())
            {
                string scope = identity.User.Value + "|" + process.SessionId + "|" + AppDomain.CurrentDomain.BaseDirectory.ToUpperInvariant();
                return "LightSpace-" + BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(scope)), 0, 16).Replace("-", "");
            }
        }

        internal static NamedPipeServerStream Listen(bool companion = false)
        {
            using (var identity = WindowsIdentity.GetCurrent())
                return Listen(companion ? Name + "-pair" : Name, "D:P(A;;GA;;;" + identity.User.Value + ")");
        }

        internal static NamedPipeServerStream Listen(string pipeName, string dacl)
        {
            var security = new RawSecurityDescriptor(dacl);
            byte[] bytes = new byte[security.BinaryLength];
            security.GetBinaryForm(bytes, 0);
            var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                var attr = new Attributes { Size = Marshal.SizeOf(typeof(Attributes)), Descriptor = pin.AddrOfPinnedObject() };
                // Duplex, asynchronous, first instance only, reject remote clients.
                var handle = CreateNamedPipe(@"\\.\pipe\" + pipeName, 0x40080003, 8, 1, 65536, 65536, 0, ref attr);
                if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                try { return new NamedPipeServerStream(PipeDirection.InOut, true, false, handle); }
                catch { handle.Dispose(); throw; }
            }
            finally { pin.Free(); }
        }

        internal static void Verify(PipeStream pipe, bool server)
        {
            uint pid;
            bool ok = server ? GetNamedPipeClientProcessId(pipe.SafePipeHandle, out pid) :
                GetNamedPipeServerProcessId(pipe.SafePipeHandle, out pid);
            if (!ok || pid == 0) throw new IOException("无法识别本地连接。");
            using (var peer = Process.GetProcessById((int)pid))
            using (var current = Process.GetCurrentProcess())
            {
                string expected = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, server ? "LightSpace.Mcp.exe" : "轻境.exe");
                if (peer.SessionId != current.SessionId || !String.Equals(peer.MainModule.FileName, expected, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("请使用同一目录下的轻境程序和连接器。");
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Attributes { internal int Size; internal IntPtr Descriptor; internal int Inherit; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafePipeHandle CreateNamedPipe(string path, uint open, int mode, int instances, int output, int input, int timeout, ref Attributes sa);
        [DllImport("kernel32.dll")] private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);
        [DllImport("kernel32.dll")] private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
    }
}
