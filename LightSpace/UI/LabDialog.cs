using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace LightSpace
{
    internal sealed class LabDialog : Sheet
    {
        private readonly ComboBox engine, duration;
        private readonly Label detail, material, scope;
        private readonly ActionButton clear;
        private byte[] selected;
        private string format;
        internal Options Choices { get; private set; }

        internal LabDialog() : base("实验室", "只用独立标准账户 LightSpaceAgent。程序不会接管你的键鼠，网络没有隔离。\r\n请仅运行可信代码。助手提交的每份代码都要在本机单独审核。", "启动实验室", 654, 472)
        {
            Ui.TextLabel(this, "运行环境", 14, true).Place(24, 94, W - 228, 23);
            Ui.TextLabel(this, "任务时长", 14, true).Place(W - 158, 94, 134, 23);
            engine = Ui.Combo(this, "Python 3.13   ·   自带文档处理库", "C++17   ·   Clang / LLVM",
                "C17   ·   Clang / LLVM", "Java 21   ·   本机 JDK", "C# 5   ·   .NET Framework", "仅处理文档   ·   关闭代码提交");
            engine.AccessibleName = "实验环境";
            engine.Place(24, 121, W - 199, 32);
            duration = Ui.Combo(this, "5 分钟", "15 分钟", "30 分钟", "60 分钟");
            duration.AccessibleName = "任务时长";
            duration.SelectedIndex = 1;
            duration.Place(W - 158, 121, 134, 32);
            detail = Ui.TextLabel(this, "", 13, false, Ui.Muted);
            detail.Place(24, 151, W - 48, 40);
            Ui.TextLabel(this, "选一份实验材料（可选）", 14, true).Place(24, 195, W - 48, 24);
            material = Ui.TextLabel(this, "", 14, false, Ui.Deep);
            material.Place(24, 222, W - 48, 25);
            Ui.Button(this, "选择材料", Pick, Tone.Normal, Glyph.Folder).Place(24, 251, 116, 34);
            Ui.Button(this, "用模拟 CSV", delegate
            {
                Use("csv", Wire.Utf8.GetBytes("测点,最小延迟(ms),最大延迟(ms),平均延迟(ms)\n教学楼,10,16,13\n图书馆,20,28,24\n宿舍楼,8,12,10\n"), "模拟测量.csv");
            }).Place(150, 251, 120, 34);
            clear = Ui.Button(this, "移除", delegate { Use(null, null, null); }, Tone.Quiet);
            clear.Place(278, 251, 72, 34);
            scope = Ui.TextLabel(this, "", 13, false, Ui.Muted);
            scope.Place(24, 292, W - 48, H - 361);
            engine.SelectedIndexChanged += delegate { UpdateStatus(); };
            Use(null, null, null);
        }

        private string Engine { get { return LabSpec.Languages[engine.SelectedIndex]; } }

        private void UpdateStatus()
        {
            Feedback.Text = "";
            string issue = LabSpec.Missing(Engine);
            detail.Text = issue ?? (Engine == "documents" ? "可提取正文、编写报告，生成 Word、Excel、PowerPoint 和 PDF。" :
                (Engine == "java" ? "单文件 Main.java，请用 Main 主类。" : "单文件 " + LabSpec.SourceName(Engine) + "，支持导入 VS Code 保存的 UTF-8 源码。") +
                " 程序运行上限 5 秒。");
            detail.ForeColor = issue == null ? Ui.Deep : Ui.Red;
            scope.Text = "支持 PDF、DOCX、XLSX、PPTX、TXT、LOG、MD、CSV，最多 5 MiB。只读取所选副本。\r\n" +
                (Engine == "documents" ? "授权读取后，助手能查看提取的正文。报告需要你另存。" :
                    "程序可读提取的正文 material.txt。授权读取后，助手也能查看正文。");
            Apply.Enabled = issue == null;
            clear.Enabled = selected != null;
        }

        private void Use(string ext, byte[] data, string name)
        {
            selected = data;
            format = ext;
            material.Text = data == null ? "不导入文件，直接使用内置示例或空白任务" :
                name + "    ·    " + ((data.Length + 1023) / 1024) + " KiB";
            UpdateStatus();
        }

        private void Pick(object sender, EventArgs e)
        {
            using (var picker = new OpenFileDialog { Title = "选择一份本地材料", CheckFileExists = true,
                RestoreDirectory = true, Multiselect = false, DereferenceLinks = false,
                Filter = "实验材料|*.pdf;*.docx;*.xlsx;*.pptx;*.txt;*.log;*.md;*.csv" })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var path = picker.FileName;
                    var data = AuthorizedFolder.SnapshotFile(path, LabSpec.Materials, LabSpec.InputBytes);
                    Use(Path.GetExtension(path).Substring(1).ToLowerInvariant(), data, Path.GetFileName(path));
                }
                catch (Exception error)
                {
                    Use(null, null, null);
                    Feedback.Text = error is FileGrantException ? error.Message : "无法读取，请选择一个本地普通文件。";
                }
            }
        }

        protected override void Commit()
        {
            if (!Apply.Enabled) return;
            Choices = new Options { Kind = SpaceKind.Lab, UseAgent = true, Engine = Engine,
                Minutes = new[] { 5, 15, 30, 60 }[duration.SelectedIndex], MaterialFormat = format, MaterialBytes = selected };
            DialogResult = DialogResult.OK;
        }
    }
}
