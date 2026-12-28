using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace LightSpace
{
    internal static partial class LabTests
    {
        private static string NewFixture(string prefix)
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, prefix + Guid.NewGuid().ToString("N"));
            if (Directory.Exists(path)) throw new IOException("Test path already in use");
            return Directory.CreateDirectory(path).FullName;
        }

        private static void CheckLocalFiles()
        {
            string folder = NewFixture("LabFiles-");
            string cpp = Path.Combine(folder, "测量.cxx");
            string log = Path.Combine(folder, "模拟.LOG");
            try
            {
                byte[] source = Wire.Utf8.GetBytes("// 模拟\nint main(){return 0;}");
                Saving.WriteNew(cpp, "cxx", source);
                Saving.WriteNew(log, "log", Wire.Utf8.GetBytes(LabView.ExampleRecords));
                byte[] snapshot = AuthorizedFolder.SnapshotFile(cpp, LabSpec.SourceExtensions("cpp"), LabSpec.Source * 4);
                Reject(() => AuthorizedFolder.SnapshotFile(cpp, LabSpec.SourceExtensions("c"), LabSpec.Source * 4),
                    "C task imported C++ source");
                bool denied = false;
                try { Saving.WriteNew(cpp, "cxx", new byte[] { 1 }); }
                catch (IOException) { denied = true; }
                Expect(denied && File.ReadAllBytes(cpp).SequenceEqual(source), "Replaced an existing source");
                File.WriteAllText(cpp, "changed");
                Expect(snapshot.SequenceEqual(source), "Snapshot changed after import");
                Expect(Wire.Utf8.GetString(AuthorizedFolder.SnapshotFile(log, LabSpec.Materials, LabSpec.InputBytes))
                    == LabView.ExampleRecords, "Chinese log not imported");
                Reject(() => AuthorizedFolder.SnapshotFile(cpp, LabSpec.Materials, LabSpec.InputBytes), "Accepted wrong material format");
                Reject(() => AuthorizedFolder.SnapshotFile(log, LabSpec.Materials, 4), "Accepted oversized file");
                Reject(() => Saving.WriteNew(cpp, "pdf", source), "Accepted incorrect export suffix");
                File.WriteAllBytes(log, new byte[0]);
                Reject(() => AuthorizedFolder.SnapshotFile(log, LabSpec.Materials, LabSpec.InputBytes), "Accepted empty file");
                File.SetAttributes(log, FileAttributes.ReadOnly);
                using (var pinned = new AuthorizedFolder(folder)) pinned.DeleteReadOnlyScratch(Path.GetFileName(log));
                Expect(!File.Exists(log), "Read-only scratch cleanup failed");
                Console.WriteLine("PASS picked source and log snapshots, limits, file type, immutable input, no overwrite");
            }
            finally
            {
                File.Delete(cpp);
                if (File.Exists(log)) File.SetAttributes(log, FileAttributes.Normal);
                File.Delete(log);
                Directory.Delete(folder, false);
            }
        }

        private static void DocumentBoundaries(Workspace task)
        {
            string longTitle = new string('测', 70) + "小结";
            var slides = task.Lab.Prepare("pptx", longTitle, "# 记录\n内容", false, CancellationToken.None);
            Expect(slides.Preview.Contains(longTitle), "Lost part of the slide title");
            const string plain = "|原样保留|\n|列数|不一致|";
            var word = task.Lab.Prepare("docx", Title, plain, false, CancellationToken.None);
            Expect(word.Preview.Contains(plain), "Lost text while handling non-table pipe characters");
            var multi = task.Lab.Prepare("pdf", Title,
                String.Join("\n", Enumerable.Range(1, 65).Select(i => "模拟测量第 " + i + " 组")), false, CancellationToken.None);
            Expect(multi.Preview.Contains("第 2 页") && multi.Preview.Contains("第 65 组"), "Multi-page PDF incomplete");
            Console.WriteLine("PASS full-length Chinese slide title, non-tabular text and multi-page PDF");
        }

        // Opt-in, test binary only. All six files are derived from built-in,
        // fictional data. The caller cannot supply a source or destination.
        internal static int Examples()
        {
            string folder = NewFixture("LabExamples-");
            string log = Path.Combine(folder, "模拟数据.log");
            Saving.WriteNew(log, "log", Wire.Utf8.GetBytes(LabView.ExampleRecords));
            Saving.WriteNew(Path.Combine(folder, "main.py"), "py", Wire.Utf8.GetBytes(LabView.NetworkSource()));
            var bytes = AuthorizedFolder.SnapshotFile(log, LabSpec.Materials, LabSpec.InputBytes);
            using (var owner = new Coordinator())
            {
                owner.Start(TaskFor("python", "log", bytes));
                var task = owner.State().Space;
                var result = Run(owner, task, LabView.NetworkSource());
                Expect(result.State == "ok" && result.Output.Contains("20.0%"), "Log summary failed");
                foreach (var fmt in LabSpec.Formats)
                {
                    var report = task.Lab.Prepare(fmt, "网络连通性实验（模拟数据）", result.Output, false, CancellationToken.None);
                    Expect(!report.Truncated && report.Preview.Contains("20.0%") &&
                        report.Preview.Contains("VRP"), "Incomplete generated " + fmt);
                    string file = Path.Combine(folder, "模拟网络实验." + fmt);
                    Saving.WriteNew(file, fmt, report.Bytes);
                    Expect(AuthorizedFolder.SnapshotFile(file, LabSpec.Materials, LabSpec.InputBytes).SequenceEqual(report.Bytes),
                        "Export mismatch " + fmt);
                }
                Closed(owner, task);
            }
            Console.WriteLine("PASS saved synthetic source, log and four reports in " + folder);
            return 0;
        }
    }
}
