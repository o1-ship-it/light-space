using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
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

        // A 2560 x 1600 window with a native frame exceeds the old 2.2 MP
        // bound. Permit that geometry without enlarging the pipe, accepting
        // arbitrary containers or allocating a second full raw image.
        internal const int MaxFramePixels = 4400000;
        internal const int MaxPackedBytes = 2200000 * 4 + 65536;
        private const int Stripe = 64 * 1024;

        internal static bool FitsFrame(int width, int height)
        {
            return width > 0 && width <= 4096 && height > 0 && height <= 4096 &&
                width * height <= MaxFramePixels;
        }

        private sealed class PackedBuffer : MemoryStream
        {
            public override void Write(byte[] bytes, int offset, int count)
            {
                if (count > MaxPackedBytes - Position) throw new LiveFailure("frame_bytes");
                base.Write(bytes, offset, count);
            }
        }

        private static void VisitPixels(Size size, Bitmap source, Action<byte[],int> visit)
        {
            Check(source.Size == size && FitsFrame(size.Width, size.Height));
            int total = size.Width * size.Height * 4;
            var pixels = new byte[Math.Min(Stripe, total)];
            var bits = source.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                Check(bits.Stride == size.Width * 4);
                for (int offset = 0; offset < total; offset += pixels.Length)
                {
                    int length = Math.Min(pixels.Length, total - offset);
                    Marshal.Copy(IntPtr.Add(bits.Scan0, offset), pixels, 0, length);
                    // GDI's unused fourth byte need not survive two identical paints.
                    for (int i = 3; i < length; i += 4) pixels[i] = 0;
                    visit(pixels, length);
                }
            }
            finally { source.UnlockBits(bits); }
        }

        internal static byte[] PixelDigest(Bitmap source)
        {
            using (var sha = SHA256.Create())
            {
                VisitPixels(source.Size, source, (bytes, count) => sha.TransformBlock(bytes, 0, count, bytes, 0));
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return sha.Hash;
            }
        }

        internal static string PackPixels(Size size, Bitmap source)
        {
            using (var output = new PackedBuffer())
            {
                using (var compressed = new DeflateStream(output, CompressionMode.Compress, true))
                    VisitPixels(size, source, (bytes, count) => compressed.Write(bytes, 0, count));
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
            Check(FitsFrame(size.Width, size.Height));
            int total = size.Width * size.Height * 4;
            var encoded = Bytes(value, Math.Min(total + 65536, MaxPackedBytes));
            var pixels = new byte[Math.Min(Stripe, total)];
            var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
            try
            {
                var bits = bitmap.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                try
                {
                    Check(bits.Stride == size.Width * 4);
                    using (var input = new MemoryStream(encoded, false))
                    using (var compressed = new DeflateStream(input, CompressionMode.Decompress))
                    {
                        for (int offset = 0; offset < total; )
                        {
                            int count = compressed.Read(pixels, 0, Math.Min(total - offset, pixels.Length));
                            Check(count > 0);
                            Marshal.Copy(pixels, 0, IntPtr.Add(bits.Scan0, offset), count);
                            offset += count;
                        }
                        Check(compressed.ReadByte() == -1);
                    }
                }
                finally { bitmap.UnlockBits(bits); }
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }
    }
}
