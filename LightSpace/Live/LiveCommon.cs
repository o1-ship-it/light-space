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
                case "partial": return "授权已变化，后续步骤已中止。先前的操作可能已经生效，请核对结果，勿重复提交。";
                case "expired": return "提交前授权已失效或任务已暂停，未执行操作。";
                case "managed": return "此选项仅适用于兼容的 .NET Framework 图形程序（x64 或 AnyCPU）。请核对程序类型。";
                case "app_launch": return "独立账户无法启动所选程序。请核对安装位置、依赖和访问权限。";
                case "access": return "独立账户无法读取这个程序。请选所有用户均可访问的安装位置，轻境不会调整权限或换账户。";
                case "elevation": return "此程序需要管理员权限。轻境只以普通权限启动，不会请求提权。";
                case "ui_access": return "此程序需要特殊的界面访问权限，轻境不会启动。";
                case "manifest": return "无法核对程序的运行权限声明，已取消启动。";
                case "running": return "已有同名程序在运行，为避免转交已有窗口，本次未启动。";
                case "image_changed": return "已选程序的内容发生变化，请重新选择。";
                case "choose_window": return "原窗口不可用，请点「切换窗口」重新选择本次任务中的窗口。";
                case "window_id": return "窗口清单已变化，请重新列出并选择本次应用窗口。";
                case "missing": return "需要安装在 Program Files 的 Firefox。未尝试打开日常浏览器。";
                case "launch": return "所选浏览器未能启动，请检查安装位置、版本与任务状态。";
                case "port": return "未能核对本次 Firefox 的本机连接，已拒绝访问。";
                case "browser": return "浏览器连接中断或不支持所需接口。请结束后重新启动。";
                case "redirect_scope": return "页面跳转到了未授权站点，已拦截。未读取跳转内容。";
                case "verification_unavailable": return "独立 Firefox 遇到网站真人验证，暂不支持在此模式接管。已停止读取和操作，请勿重复提交。";
                case "verification_scope": return "百度跳转到安全验证页，本次未授权验证站点。请在新任务中由本人确认范围。";
                case "verification_required": return "请本人在轻境任务画面点「本人验证」，完成后点「恢复助手」。助手不能读取或操作验证页。";
                case "verification_left": return "已离开验证页，请核对页面并恢复助手。";
                case "navigation": return "页面无法打开。请确认已列入本次 HTTPS 站点，网络及代理可用。";
                case "proxy_required": return "站点解析为代理虚拟地址，无法直连。若信任本机代理，请重新选择浏览器并勾选「本次使用本机 HTTP 代理」。";
                case "timeout": return "应用响应超时，结果未确认。请核对任务状态后再试。";
                case "unsupported": return "暂不支持这个程序或控件，未使用系统输入。";
                case "window": return "未找到任务内可用窗口。程序可能已退出、转交其他实例或不支持后台运行。";
                case "pixels": return "程序没有绘出有效画面。可尝试读取控件或切换窗口，未截取桌面。";
                case "frame_pixels": return "截图后窗口的像素发生变化。请等画面稳定后重新取图，未发送操作。";
                case "frame_bounds": return "窗口位置或尺寸发生变化，请重新取图。";
                case "frame_target": return "提交时目标控件已变化或失效，未发送操作。";
                case "frame_changed": return "画面已变化、已使用或已超过 60 秒。请重新取图并核对目标。";
                case "menu": return "菜单项已过期、被禁用或不支持。请重新读取菜单，未执行命令。";
                case "key_target": return "按键目标、文本或选区已经变化，请重新列出可用目标。";
                case "key": return "该目标不支持这个键。未模拟系统输入。";
                case "overview": return "窗口总览没有可用画面。可以列出窗口，逐个查看控件。";
                case "point": return "请选择同一可用画布内的位置。不能跨控件拖动、操作窗口边框或直接点选输入框。";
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

        internal static bool HasMembers(SafeFileHandle job, int exclude = 0)
        {
            Accounting info;
            return !job.IsClosed && QueryInformationJobObject(job, 1, out info, Marshal.SizeOf(typeof(Accounting)), IntPtr.Zero)
                && info.Active > exclude;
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
