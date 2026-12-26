using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    internal sealed class LiveFailure : Exception
    {
        internal readonly string Code;
        internal LiveFailure(string code) : base(Explain(code)) { Code = code; }
        internal static string Explain(string code)
        {
            switch (code)
            {
                case "missing": return "需要安装在 Program Files 的 Firefox。未尝试打开日常浏览器。";
                case "launch": return "所选浏览器未能启动，请检查安装位置、版本与任务状态。";
                case "port": return "未能核对本次 Firefox 的本机连接，已拒绝访问。";
                case "browser": return "浏览器连接中断或不支持所需接口。请结束后重新启动。";
                case "navigation": return "页面无法打开。请确认已列入本次 HTTPS 站点，网络及代理可用。";
                case "timeout": return "应用响应超时，结果未确认。请核对任务状态后再试。";
                case "unsupported": return "暂不支持这个程序或控件，未使用系统输入。";
                case "window": return "未找到本次进程的可用主窗口。单实例、商店或多进程程序可能不兼容。";
                case "pixels": return "应用没有返回可靠的画面，可能使用了硬件加速。未截取桌面。";
                case "stale": return "页面或控件已变化，请重新获取控件清单。";
                case "scope": return "超出本次允许的站点或窗口范围。";
                case "result": return "无法核对操作结果，请重新读取或查看画面，勿重复提交。";
                default: return "后台应用无法完成请求。未切换到前台操作。";
            }
        }
    }

    internal interface ILiveSurface : IDisposable
    {
        bool Valid { get; }
        Map Inspect(int offset);
        void Act(string id, string action, string text);
        void Open(int index);
        int Scroll(int percent);
        Bitmap Capture();
    }

    internal static class LiveCommon
    {
        internal const int MaxControls = 96, MaxText = 12000, MaxValue = 2000;
        internal static string Clip(string value, int limit)
        {
            if (value == null) return "";
            if (value.Length <= limit) return value;
            if (limit > 0 && Char.IsHighSurrogate(value[limit - 1])) limit--;
            return value.Substring(0, limit);
        }

        internal static bool IsId(string id)
        {
            Guid value;
            return id != null && Guid.TryParseExact(id, "N", out value) && value != Guid.Empty;
        }

        internal static void CheckText(string value)
        {
            if (value == null || value.Length > MaxValue) throw new ArgumentException("请提供不超过 2000 字的纯文本。");
            foreach (char c in value)
                if (Char.IsControl(c) && c != '\r' && c != '\n' && c != '\t') throw new ArgumentException("不接受控制字符。");
            Wire.Utf8.GetByteCount(value);
        }

        [DllImport("kernel32.dll")] internal static extern bool IsProcessInJob(IntPtr process, SafeFileHandle job, out bool member);
        [DllImport("kernel32.dll")] internal static extern bool TerminateJobObject(SafeFileHandle job, uint code);
        [DllImport("kernel32.dll")] private static extern bool QueryInformationJobObject(SafeFileHandle job, int type, out Accounting info, int size, IntPtr used);
        [StructLayout(LayoutKind.Sequential)]
        struct Accounting
        {
            internal long User, Kernel, UserPeriod, KernelPeriod;
            internal uint Faults, Total, Active, Killed;
        }

        internal static void Stop(SafeFileHandle job)
        {
            if (job == null || job.IsInvalid || job.IsClosed) return;
            using (job)
            {
                TerminateJobObject(job, 1);
                for (int i = 0; i < 175; i++)
                {
                    Accounting info;
                    if (QueryInformationJobObject(job, 1, out info, Marshal.SizeOf(typeof(Accounting)), IntPtr.Zero) && info.Active == 0)
                        return;
                    Thread.Sleep(20);
                }
                throw new IOException("未能核对后台进程已全部结束。");
            }
        }
    }
}
