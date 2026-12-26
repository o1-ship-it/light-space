using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace LightSpace
{
    internal static class IconFile
    {
        internal static void Main(string[] args)
        {
            int[] sizes = { 16, 24, 32, 48, 64, 128, 256 };
            List<byte[]> entries = new List<byte[]>();
            foreach (int size in sizes)
            {
                using (var data = new MemoryStream())
                using (var png = new Bitmap(size, size, PixelFormat.Format32bppArgb))
                using (var g = Graphics.FromImage(png))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    Ui.Rounded(g, new Rectangle(0, 0, size, size), size / 4, Ui.Deep);
                    Ui.Mark(g, Glyph.Brand, Ui.Mint, size / 16, size / 32, size - size / 8);
                    png.Save(data, ImageFormat.Png);
                    entries.Add(data.ToArray());
                }
            }
            using (var writer = new BinaryWriter(File.Create(args[0])))
            {
                writer.Write((ushort)0);
                writer.Write((ushort)1);
                writer.Write((ushort)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    writer.Write((byte)sizes[i]);
                    writer.Write((byte)sizes[i]);
                    writer.Write((ushort)0);
                    writer.Write((ushort)1);
                    writer.Write((ushort)32);
                    writer.Write((uint)entries[i].Length);
                    writer.Write((uint)offset);
                    offset += entries[i].Length;
                }
                foreach (var frame in entries) writer.Write(frame);
            }
        }
    }
}
