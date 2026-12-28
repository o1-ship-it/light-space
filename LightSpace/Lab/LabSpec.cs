using System;
using System.IO;
using System.Linq;

namespace LightSpace
{
    internal static class LabSpec
    {
        internal const int Source = 32768, Input = 16384, Material = 60000, Report = 24000;
        internal const int InputBytes = 5 * 1024 * 1024, OutputBytes = 2 * 1024 * 1024;
        internal static readonly string[] Languages = Operation.Languages.Concat(new[] { "documents" }).ToArray();
        internal static readonly string[] Formats = Operation.Formats;
        internal static readonly string[] Materials = { "log", "txt", "md", "csv", "pdf", "docx", "xlsx", "pptx" };

        internal static bool Native(string engine) { return engine == "c" || engine == "cpp"; }

        internal static string Label(string engine)
        {
            switch (engine)
            {
                case "python": return "Python 3.13";
                case "c": return "C17";
                case "cpp": return "C++17";
                case "java": return "Java 21";
                case "csharp": return "C# 5";
                case "documents": return "仅处理文档";
                default: throw new ArgumentException("请选择实验语言。");
            }
        }

        internal static string SourceName(string engine)
        {
            switch (engine)
            {
                case "python": return "main.py";
                case "c": return "main.c";
                case "cpp": return "main.cpp";
                case "java": return "Main.java";
                case "csharp": return "Main.cs";
                default: throw new InvalidOperationException("本次任务没有启用代码运行。");
            }
        }

        internal static string[] SourceExtensions(string engine)
        {
            return engine == "cpp" ? new[] { "cpp", "cc", "cxx" } :
                new[] { Path.GetExtension(SourceName(engine)).Substring(1) };
        }

        internal static string JavaBin()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Java", "jdk-21", "bin");
        }

        internal static string Csc()
        {
            return Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "csc.exe");
        }

        internal static string Missing(string engine)
        {
            if (!Languages.Contains(engine)) return "请选择实验语言。";
            if (LabKits.Runtime.Length != 64 || !File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "LightSpace.Lab.zip")))
                return "缺少 Python 和文档运行包，请使用带实验室的完整版本。";
            if (Native(engine) && (LabKits.Native.Length != 64 ||
                !File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "LightSpace.Native.zip"))))
                return "缺少 C 和 C++ 工具包，请使用带编译器的完整版本。";
            if (engine == "java" && (!File.Exists(Path.Combine(JavaBin(), "javac.exe")) ||
                !File.Exists(Path.Combine(JavaBin(), "java.exe"))))
                return @"未找到本机 Program Files\Java\jdk-21 下的 JDK。";
            if (engine == "csharp" && !File.Exists(Csc())) return "未找到 .NET Framework 的 C# 编译器。";
            return null;
        }

        internal static void ValidateProgram(string code, string stdin)
        {
            if (code == null || stdin == null || code.Replace("\r\n", "").Contains("\r") || stdin.Replace("\r\n", "").Contains("\r") ||
                !Operation.ProgramText(code, Source) || String.IsNullOrWhiteSpace(code) || !Operation.ProgramText(stdin, Input))
                throw new InvalidOperationException("请检查代码和输入，移除不支持的控制字符并缩短过长的文本。");
        }

        internal static void ValidateReport(string fmt, string title, string text)
        {
            if (!Formats.Contains(fmt) || !Operation.ProgramText(title, 72) || String.IsNullOrWhiteSpace(title) ||
                title.IndexOfAny(new[] {'\n', '\r', '\t'}) >= 0 || !Operation.ProgramText(text, Report) ||
                String.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("请检查所选格式、标题和正文长度。");
        }

        internal static string Explanation(string reason)
        {
            switch (reason)
            {
                case "too_large": return "材料、页数、解压后内容或输出过大，请拆分后重试。";
                case "unsafe": return "材料含宏、外部链接、嵌入对象或异常结构，已停止。请另存干净副本。";
                case "format": return "文档格式不符、内容损坏或不支持，请核对后重试。";
                case "encrypted": return "不支持加密 PDF。";
                case "encoding": return "文本材料需要使用 UTF-8 编码。";
                case "no_text": return "没有提取到正文。扫描件和图片需要先做文字识别。";
                case "layout": return "排版超出当前限制，请缩短标题或拆分正文。";
                case "timeout": return "超过运行时限，已终止本次进程。";
                case "output_limit": return "输出超过上限，已终止本次进程。";
                case "write_limit": return "写入量超过上限，已终止本次进程。";
                case "cancelled": return "已取消本次运行。";
                case "toolchain": return "独立账户无法使用所选环境，请检查运行包或编译器。";
                case "cleanup": return "临时文件清理未确认，已停止本次执行器。请检查任务状态。";
                case "quota": return "本任务的操作次数已达上限，请结束后新建任务。";
                default: return "实验执行失败，请检查材料、运行包或独立账户状态。";
            }
        }
    }
}
