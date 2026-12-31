#if LIGHTSPACE_CHECKS
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal static partial class ApplicationTests
    {
        // Deliberately separate from the unmodified, plugin-free editor test.
        internal static int AkelPage()
        {
            return AkelProof.Run();
        }

        private static class AkelProof
        {
            private const int Width = 730, Header = 18 * 4, MaxRecord = Header + Width * 420 * 4;
            private const string ArchiveHash = "167BE6DF1473EBDE965074DE804D1A26DA87990C651B9EDE47A6C37790F567A0";
            private const string Wide = "H H H H H H H H H H H H", Narrow = "H H", Anchor = "PAGE 4816";

            private static string Hash(byte[] bytes)
            {
                using (var sha = SHA256.Create())
                    return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
            }

            private static void Create(string path, byte[] data)
            {
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    file.Write(data, 0, data.Length);
            }

            private static byte[] Trial(bool first, byte[] archiveBytes, byte[] plugin)
            {
                var account = AgentIdentity.Load();
                using (var tree = new AgentFolder(account.Sid, Guid.NewGuid(), Guid.NewGuid(), true))
                {
                    using (var archive = new ZipArchive(new MemoryStream(archiveBytes, false), ZipArchiveMode.Read))
                    foreach (var name in new[] { "AkelPad.exe", "akeledit.dll" })
                    using (var source = archive.GetEntry(name).Open())
                    using (var dest = File.Open(Path.Combine(tree.Root, name), FileMode.CreateNew, FileAccess.Write))
                        source.CopyTo(dest);
                    string folder = Path.Combine(tree.Root, "AkelFiles", "Plugs");
                    Directory.CreateDirectory(folder);
                    Create(Path.Combine(folder, "ViewProbe.dll"), plugin);
                    Create(Path.Combine(tree.Root, "page.request"), Encoding.ASCII.GetBytes(first ? "LS-AKEL-PAGE-A" : "LS-AKEL-PAGE-B"));
                    string document = Path.Combine(tree.Home, first ? "page-a.txt" : "page-b.txt");
                    string expected = String.Join("\r\n", first ? Wide : Narrow, first ? Narrow : Wide, Anchor);
                    byte[] content = Encoding.ASCII.GetBytes(expected);
                    Create(document, content);
                    string ini = "[Options]\r\nSaveSettings=2\r\nCmdLineBegin=/OpenFile(\"" + document +
                        "\", 65001, 0)\r\nCmdLineEnd=/Call(\"ViewProbe::Main\")\r\n";
                    Create(Path.Combine(tree.Root, "AkelPad.ini"), Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(ini)).ToArray());

                    string path = Path.Combine(tree.Root, "AkelPad.exe");
                    ApplicationImage image;
                    ApplicationChannel.CheckProgram(path, out image, true);
                    var options = OptionsFor(path);
                    options.ProgramDigest = image.Fingerprint;
                    Check(options.UseAgent, "AkelPad requires the independent account");
                    using (var task = new Workspace(options))
                    using (var watch = new UsageSample.ForegroundCheck(task))
                    {
                        Check(task.IsAgent && task.Valid && task.ExecutionIdentity == "light_space_agent", "Wrong execution identity");
                        string record = Path.Combine(tree.Home, "probe.bin");
                        WaitForEditor(() => File.Exists(record), "No completed AkelPad probe");
                        byte[] data = AuthorizedFolder.SnapshotFile(record, new[] { "bin" }, MaxRecord);
                        string title = Path.GetFileName(document) + " - AkelPad";
                        var top = task.AppWindows().Single();
                        Check(Equals(top["primary_process"], true) && Equals(top["selected"], true) &&
                            Equals(top["enabled"], true) && Equals(top["dialog"], false) && Equals(top["title"], title), "Wrong AkelPad window");
                        var view = task.Inspect(0);
                        var field = ((object[])view["controls"]).Cast<Map>().Single(x => Equals(x["action"], "set_text"));
                        Check(Equals(view["title"], title) && Equals(view["text"], expected + "\r\n") && view["nextOffset"] == null &&
                            Equals(field["role"], "text") && Equals(field["value"], expected), "Wrong editor buffer");
                        Check(AuthorizedFolder.SnapshotFile(document, new[] { "txt" }, 128).SequenceEqual(content) && task.Valid,
                            "Document changed during render");
                        return data;
                    }
                }
            }

            private sealed class Line
            {
                internal readonly int[] Rgb;
                internal int Ink, Right, Groups, Untouched;

                internal Line(BinaryReader input, int height)
                {
                    Rgb = new int[Width * height];
                    var columns = new bool[Width];
                    for (int i = 0; i < Rgb.Length; ++i)
                    {
                        int color = Rgb[i] = input.ReadInt32() & 0xffffff;
                        if (color == 0xff00fb) ++Untouched;
                        if ((color >> 16) + ((color >> 8) & 255) + (color & 255) >= 3 * 135) continue;
                        ++Ink;
                        columns[i % Width] = true;
                    }
                    for (int x = 0; x < Width; ++x)
                    {
                        if (!columns[x]) continue;
                        Right = x + 1;
                        if (x == 0 || !columns[x - 1]) ++Groups;
                    }
                }
            }

            private sealed class Observation
            {
                internal int[] Dimensions;
                internal Line[] Rows;
                internal bool EmptyBaseline;
            }

            private static Observation ReadPage(byte[] data, int sample)
            {
                Check(data.Length >= Header, "Incomplete probe record");
                using (var stream = new BinaryReader(new MemoryStream(data, false)))
                {
                    Check(stream.ReadInt32() == 0x314b5041 && stream.ReadInt32() == sample, "Wrong probe version or sample");
                    int stage = stream.ReadInt32(), w = stream.ReadInt32(), h = stream.ReadInt32();
                    int changed = stream.ReadInt32(), redraw = stream.ReadInt32();
                    int begin = stream.ReadInt32(), draw = stream.ReadInt32(), end = stream.ReadInt32(), other = stream.ReadInt32();
                    int width = stream.ReadInt32(), line = stream.ReadInt32(), right = stream.ReadInt32(), bottom = stream.ReadInt32();
                    int more = stream.ReadInt32(), lastLine = stream.ReadInt32(), lastChar = stream.ReadInt32();
                    Console.WriteLine("Sample {0} stage={1} client={2}x{3} WM_PRINTCLIENT changed={4} redraw={5} paint={6}/{7}/{8}/{9}",
                        sample, stage, w, h, changed, redraw, begin, draw, end, other);
                    Console.WriteLine("AEM_PRINTPAGE width={0} line={1} output={2}x{3} more={4} end={5},{6} record SHA256={7}",
                        width, line, right, bottom, more, lastLine, lastChar, Hash(data));
                    Check(stage == 6 && w >= 48 && h >= 24 && w <= 4096 && h <= 4096 && w * h <= 4400000,
                        "Probe incomplete or invalid client");
                    Check(width == Width && line >= 8 && line <= 140 && right > 0 && right <= Width && bottom == 3 * line &&
                        more == 0 && lastLine == 2 && lastChar == Anchor.Length && data.Length == Header + Width * bottom * 4,
                        "Wrong page bounds, range or payload size");
                    var rows = Enumerable.Range(0, 3).Select(i => new Line(stream, line)).ToArray();
                    foreach (var row in rows)
                    {
                        Console.WriteLine("Ink pixels={0} right={1} groups={2} sentinel={3}", row.Ink, row.Right, row.Groups, row.Untouched);
                        Check(row.Ink >= line && row.Ink < row.Rgb.Length / 2 && row.Right > 0 && row.Right <= right,
                            "Missing, excessive or out-of-bounds ink");
                    }
                    Line wide = rows[sample - 1], narrow = rows[2 - sample], anchor = rows[2];
                    Check(wide.Groups == 12 && narrow.Groups == 2 && wide.Right > 4 * narrow.Right && wide.Ink > 4 * narrow.Ink &&
                        narrow.Right < anchor.Right && anchor.Right < wide.Right, "Unexpected marker order or shape");
                    for (int y = 0; y < line; ++y)
                    for (int x = 0; x < narrow.Right; ++x)
                        Check(wide.Rgb[y * Width + x] == narrow.Rgb[y * Width + x], "H glyphs differ within sample");
                    return new Observation {
                        Dimensions = new[] { w, h, width, line, right, bottom },
                        Rows = rows,
                        EmptyBaseline = changed == 0 && redraw == 1 && begin == 0 && draw == 0 && end == 0 && other == 0
                    };
                }
            }

            private static void Save(string path, Line[] rows)
            {
                // The QA host constructs the PNG from validated BGRX, never decoding an external image.
                int height = rows[0].Rgb.Length / Width;
                using (var bitmap = new Bitmap(Width, 3 * height, PixelFormat.Format32bppRgb))
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    for (int y = 0; y < bitmap.Height; ++y)
                    for (int x = 0; x < Width; ++x)
                        bitmap.SetPixel(x, y, Color.FromArgb(rows[y / height].Rgb[(y % height) * Width + x] | (255 << 24)));
                    bitmap.Save(output, ImageFormat.Png);
                }
            }

            internal static int Run()
            {
                string root = AppDomain.CurrentDomain.BaseDirectory;
                string digest = Environment.GetEnvironmentVariable("LIGHTSPACE_TEST_AKEL_VIEW_SHA256");
                string zip = Environment.GetEnvironmentVariable("LIGHTSPACE_TEST_AKELPAD_ZIP");
                Check(digest != null && digest.Length == 64 && !String.IsNullOrWhiteSpace(zip), "Missing AkelPad test inputs");
                var plugin = AuthorizedFolder.SnapshotFile(Path.Combine(root, "ViewProbe.dll"), new[] { "dll" }, 8 * 1024 * 1024);
                Check(String.Equals(Hash(plugin), digest, StringComparison.OrdinalIgnoreCase), "Unexpected ViewProbe.dll");
                var archive = AuthorizedFolder.SnapshotFile(zip, new[] { "zip" }, 64 * 1024 * 1024);
                Check(Hash(archive) == ArchiveHash, "Unexpected portable AkelPad build");
                Console.WriteLine("QA only, independent AkelPad, synthetic page rendering. Plugin SHA256={0}", Hash(plugin));
                var first = ReadPage(Trial(true, archive, plugin), 1);
                var second = ReadPage(Trial(false, archive, plugin), 2);
                Check(first.Dimensions.SequenceEqual(second.Dimensions), "Changed editor or page dimensions");
                var a = first.Rows;
                var b = second.Rows;
                Check(a[0].Rgb.SequenceEqual(b[1].Rgb) && a[1].Rgb.SequenceEqual(b[0].Rgb) && a[2].Rgb.SequenceEqual(b[2].Rgb) &&
                    !a[0].Rgb.SequenceEqual(b[0].Rgb) && !a[1].Rgb.SequenceEqual(b[1].Rgb), "Stale or inconsistent page pixels");
                string folder = Path.Combine(root, "akel-page-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                using (new AuthorizedFolder(folder))
                {
                    Save(Path.Combine(folder, "page-a.png"), a);
                    Save(Path.Combine(folder, "page-b.png"), b);
                }
                Console.WriteLine("Page evidence {0}", Path.GetFileName(folder));
                Check(first.EmptyBaseline && second.EmptyBaseline, "Client or paint result differs from expected empty baseline");
                Console.WriteLine("PASS isolated document pages, swapped RGB rows and identical anchor, empty client and paint controls");
                return 0;
            }
        }
    }
}
#endif
