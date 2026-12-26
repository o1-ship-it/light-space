using System;
using System.IO;
using System.Text;

namespace LightSpace
{
    internal enum FileCommand : byte { Hello, Import, Seal, ReadInput, WriteOutput, ReadOutput, Export, ImportSnapshot }
    internal enum FileResult : byte { Ok, Denied, Text, Size, IO, Security }

    internal sealed class FileRequestException : InvalidOperationException
    {
        internal readonly FileResult Reason;
        internal FileRequestException(FileResult result) : base(Explain(result)) { Reason = result; }

        private static string Explain(FileResult result)
        {
            switch (result)
            {
                case FileResult.Text: return "仅支持有效的 UTF-8 文本，请移除二进制内容或转换编码。";
                case FileResult.Size: return "每区最多 64 个文件，单个最多 256 KiB，每区合计最多 4 MiB。";
                case FileResult.Denied: return "这项操作超出了文件任务授权。";
                case FileResult.Security: return "文件执行器未通过受限身份检查，本次任务已拒绝。";
                default: return "文件内容已变化或文件正被占用，请重新选择。";
            }
        }
    }

    internal static class FileWire
    {
        internal const int MaxFiles = 64, MaxBytes = 256 * 1024, MaxTotal = 4 * 1024 * 1024;
        internal static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        internal static readonly byte[] Empty = new byte[0];

        internal static byte[] ReadBytes(BinaryReader reader)
        {
            int size = reader.ReadInt32();
            if (size < 0 || size > MaxBytes) throw new InvalidDataException();
            byte[] result = reader.ReadBytes(size);
            if (result.Length != size) throw new EndOfStreamException();
            return result;
        }

        internal static void WriteBytes(BinaryWriter writer, byte[] bytes)
        {
            if (bytes.Length > MaxBytes) throw new InvalidDataException();
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }
    }
}
