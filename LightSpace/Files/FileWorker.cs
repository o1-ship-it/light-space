#if FILE_WORKER
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LightSpace
{
    // No path, shell, browser, plugin or arbitrary command in the protocol.
    internal sealed class FileWorker
    {
        private readonly List<byte[]> inputs = new List<byte[]>(), outputs = new List<byte[]>();
        private int inputBytes, outputBytes;
        private bool ready, allowOutputs, snapshotsOnly;

        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint thread);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder name, int size, out int used);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetUserObjectInformation(IntPtr handle, int index, out int value, int size, out int used);

        // The agent has verified the private station. Before accepting any
        // bytes, also check the restricted child reached that non-input desktop.
        private static void CheckDesktop(string task)
        {
            IntPtr desktop = GetThreadDesktop(GetCurrentThreadId());
            var name = new StringBuilder(80);
            int used, input;
            if (desktop == IntPtr.Zero ||
                !GetUserObjectInformation(desktop, 6 /* UOI_IO */, out input, sizeof(int), out used) ||
                used != sizeof(int) || input != 0 ||
                !GetUserObjectInformation(desktop, 2 /* UOI_NAME */, name, name.Capacity * 2, out used) ||
                !String.Equals(name.ToString(), "LightSpace_" + task, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException();
        }

        private static void CheckPrivateFile()
        {
            string path = typeof(FileWorker).Assembly.Location + ".private";
            try
            {
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    throw new FileRequestException(FileResult.Security);
            }
            catch (UnauthorizedAccessException) { return; }
        }

        private static int Main(string[] args)
        {
            try
            {
                bool snapshotsOnly = args.Length == 4 && args[3] == "--snapshots";
                if (args.Length != 3 && !snapshotsOnly) return 2;
                var sid = FileIsolation.TaskSid(Guid.ParseExact(args[0], "N"));
                using (var input = new AnonymousPipeClientStream(PipeDirection.In, args[1]))
                using (var output = new AnonymousPipeClientStream(PipeDirection.Out, args[2]))
                using (var reader = new BinaryReader(input, FileWire.Utf8))
                using (var writer = new BinaryWriter(output, FileWire.Utf8))
                {
                    if (reader.ReadByte() != (byte)FileCommand.Hello || reader.ReadInt32() != 0) return 2;
                    try
                    {
                        CheckPrivateFile();
                        FileIsolation.NarrowCurrentThread(sid);
                        if (snapshotsOnly) CheckDesktop(args[0]);
                        CheckPrivateFile();
                    }
                    catch
                    {
                        Send(writer, FileResult.Security, FileWire.Empty);
                        return 3;
                    }
                    Send(writer, FileResult.Ok, FileWire.Empty);
                    var worker = new FileWorker { snapshotsOnly = snapshotsOnly };
                    while (true)
                    {
                        var command = (FileCommand)reader.ReadByte();
                        int index = reader.ReadInt32();
                        try { Send(writer, FileResult.Ok, worker.Execute(command, index, reader)); }
                        catch (FileRequestException e) { Send(writer, e.Reason, FileWire.Empty); }
                    }
                }
            }
            catch (EndOfStreamException) { return 0; }
            catch { return 1; }
        }

        private static void Send(BinaryWriter writer, FileResult status, byte[] bytes)
        {
            writer.Write((byte)status);
            FileWire.WriteBytes(writer, bytes);
            writer.Flush();
        }

        private static byte[] Get(List<byte[]> files, int index)
        {
            if (index < 0 || index >= files.Count) throw new FileRequestException(FileResult.Denied);
            return files[index];
        }

        private static void Store(List<byte[]> files, ref int total, byte[] bytes)
        {
            if (files.Count >= FileWire.MaxFiles || total + bytes.Length > FileWire.MaxTotal)
                throw new FileRequestException(FileResult.Size);
            try
            {
                FileWire.Utf8.GetCharCount(bytes);
                if (Array.IndexOf(bytes, (byte)0) >= 0) throw new FileRequestException(FileResult.Text);
            }
            catch (DecoderFallbackException) { throw new FileRequestException(FileResult.Text); }
            files.Add(bytes);
            total += bytes.Length;
        }

        private byte[] Execute(FileCommand command, int index, BinaryReader reader)
        {
            // The agent's sealed protocol accepts no file handles, even before Seal.
            // Abort on malformed commands instead of following a supplied handle.
            if (snapshotsOnly && (command == FileCommand.Import || command == FileCommand.Export))
                throw new InvalidDataException();
            switch (command)
            {
                case FileCommand.Import:
                    using (var handle = new SafeFileHandle(new IntPtr(reader.ReadInt64()), true))
                    {
                        if (ready || index < 0 || index > FileWire.MaxBytes)
                            throw new FileRequestException(FileResult.Denied);
                        try
                        {
                            using (var input = new FileStream(handle, FileAccess.Read))
                            using (var source = new BinaryReader(input))
                            {
                                byte[] bytes = source.ReadBytes(index);
                                if (bytes.Length != index || input.ReadByte() != -1)
                                    throw new FileRequestException(FileResult.IO);
                                Store(inputs, ref inputBytes, bytes);
                            }
                        }
                        catch (IOException) { throw new FileRequestException(FileResult.IO); }
                    }
                    break;
                case FileCommand.ImportSnapshot:
                    // Already-authorized bytes, never a host path or handle. Always consume the
                    // bounded payload even on denial, so later frames cannot be misparsed.
                    byte[] snapshot = FileWire.ReadBytes(reader);
                    if (ready || index != inputs.Count) throw new FileRequestException(FileResult.Denied);
                    Store(inputs, ref inputBytes, snapshot);
                    break;
                case FileCommand.Seal:
                    if (ready || (index != 0 && index != 1)) throw new FileRequestException(FileResult.Denied);
                    allowOutputs = index == 1;
                    ready = true;
                    break;
                case FileCommand.ReadInput:
                    if (!ready) throw new FileRequestException(FileResult.Denied);
                    return Get(inputs, index);
                case FileCommand.WriteOutput:
                    byte[] content = FileWire.ReadBytes(reader);
                    if (!allowOutputs) throw new FileRequestException(FileResult.Denied);
                    Store(outputs, ref outputBytes, content);
                    break;
                case FileCommand.ReadOutput:
                    return Get(outputs, index);
                case FileCommand.Export:
                    using (var handle = new SafeFileHandle(new IntPtr(reader.ReadInt64()), true))
                    {
                        byte[] bytes = Get(outputs, index);
                        try
                        {
                            using (var output = new FileStream(handle, FileAccess.Write))
                            {
                                output.Write(bytes, 0, bytes.Length);
                                output.Flush(true);
                            }
                        }
                        catch (IOException) { throw new FileRequestException(FileResult.IO); }
                    }
                    break;
                default: throw new InvalidDataException();
            }
            return FileWire.Empty;
        }
    }
}
#endif
