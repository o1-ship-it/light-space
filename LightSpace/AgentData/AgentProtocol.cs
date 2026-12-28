using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // Internal to one authenticated manager/agent channel. No serialized Options,
    // reflected method names, shell commands or desktop identifiers. The Lab handshake
    // alone carries a wait-only cancel event duplicated into the verified process.
    internal static class AgentProtocol
    {
        internal static void Check(bool valid)
        {
            if (!valid) throw new InvalidDataException("独立任务的消息不符合约定。");
        }

        internal static void Keys(Map value, params string[] expected)
        {
            Check(value != null && value.Count == expected.Length);
            foreach (string key in expected) Check(value.ContainsKey(key));
        }

        internal static string Text(object value, int length)
        {
            string text = value as string;
            Check(text != null && text.Length <= length && text.IndexOf('\0') < 0);
            Wire.Utf8.GetByteCount(text);
            return text;
        }

        internal static int Number(object value, int minimum, int maximum)
        {
            Check(value is int && (int)value >= minimum && (int)value <= maximum);
            return (int)value;
        }

        internal static bool Flag(object value)
        {
            Check(value is bool);
            return (bool)value;
        }

        internal static object[] Items(object value, int maximum)
        {
            object[] items = value as object[];
            Check(items != null && items.Length <= maximum);
            return items;
        }

        internal static byte[] Bytes(object value, int maximum)
        {
            string encoded = Text(value, ((maximum + 2) / 3) * 4);
            byte[] bytes = Convert.FromBase64String(encoded);
            Check(bytes.Length <= maximum);
            return bytes;
        }

        internal static void CheckTextFile(byte[] bytes)
        {
            if (bytes.Length > FileWire.MaxBytes) throw new FileRequestException(FileResult.Size);
            try
            {
                FileWire.Utf8.GetCharCount(bytes);
                if (Array.IndexOf(bytes, (byte)0) >= 0) throw new FileRequestException(FileResult.Text);
            }
            catch (System.Text.DecoderFallbackException) { throw new FileRequestException(FileResult.Text); }
        }

        // Accept only fixed-size RGB buffers with dimensions known to the host. Never
        // ask the manager to open a foreign image container or allocate a remote size.
        private static Size Expected(SpaceKind kind)
        {
            if (kind == SpaceKind.Note) return new Size(DesktopNative.Width, DesktopNative.Height);
            if (kind == SpaceKind.Reader) return new Size(1152, 800);
            throw new InvalidDataException();
        }

        internal static string Pack(SpaceKind kind, Bitmap source)
        {
            return PackPixels(Expected(kind), source);
        }

        internal static byte[] ReadPixels(Size size, Bitmap source)
        {
            Check(source.Size == size);
            Check(size.Width > 0 && size.Width <= 4096 && size.Height > 0 && size.Height <= 4096 && size.Width * size.Height <= 2200000);
            var pixels = new byte[size.Width * size.Height * 4];
            var bits = source.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                Check(bits.Stride == size.Width * 4);
                Marshal.Copy(bits.Scan0, pixels, 0, pixels.Length);
            }
            finally { source.UnlockBits(bits); }
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 0;
            return pixels;
        }

        internal static string PackPixels(Size size, Bitmap source)
        {
            byte[] pixels = ReadPixels(size,source);
            using (var output = new MemoryStream())
            {
                using (var compressed = new DeflateStream(output, CompressionMode.Compress, true))
                    compressed.Write(pixels, 0, pixels.Length);
                return Convert.ToBase64String(output.GetBuffer(), 0, (int)output.Length);
            }
        }

        internal static Frame Unpack(SpaceKind kind, object value, bool truncated)
        {
            using (var bitmap = UnpackPixels(Expected(kind), value))
                return kind == SpaceKind.Note ? new Frame(bitmap, "独立账户 · 便笺画布", "绘制像素已核对") :
                    new Frame(bitmap, "独立账户 · 静态正文", truncated ? "阅读视图已截断" : "原生阅读视图");
        }

        internal static Bitmap UnpackPixels(Size size, object value)
        {
            Check(size.Width > 0 && size.Width <= 4096 && size.Height > 0 && size.Height <= 4096 && size.Width * size.Height <= 2200000);
            var pixels = new byte[size.Width * size.Height * 4];
            using (var input = new MemoryStream(Bytes(value, pixels.Length + 65536)))
            using (var compressed = new DeflateStream(input, CompressionMode.Decompress))
            {
                for (int offset = 0; offset < pixels.Length; )
                {
                    int count = compressed.Read(pixels, offset, pixels.Length - offset);
                    Check(count > 0);
                    offset += count;
                }
                Check(compressed.ReadByte() == -1);
            }
            var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
            try
            {
                var bits = bitmap.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                try
                {
                    Check(bits.Stride == size.Width * 4);
                    Marshal.Copy(pixels, 0, bits.Scan0, pixels.Length);
                }
                finally { bitmap.UnlockBits(bits); }
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }
    }
}
