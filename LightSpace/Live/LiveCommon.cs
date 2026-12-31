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
                case "partial": return "授权或操作目标已变化，后续步骤已中止。先前的操作可能已经生效，请核对结果，勿重复提交。";
                case "expired": return "提交前授权已失效或任务已暂停，未执行操作。";
                case "managed": return "此选项仅适用于兼容的 .NET Framework 图形程序（x64 或 AnyCPU）。请核对程序类型。";
                case "code_connect": return "VS Code 临时文档未能连接。请核对版本、访问权限及是否已有实例。";
                case "code_inactive": return "VS Code 本次选定的临时文档当前不可用。请保留已读结果，勿重复提交。";
                case "qt_runtime": return "未找到与本次程序匹配的 Qt 绘制扩展，已停止启动。";
                case "qt_connect": return "Qt 扩展未能与本次独立应用建立连接。已停止本次启动，请核对版本和扩展兼容性。";
                case "qt_pixels": return "未取得有效 Qt 客户区。程序可能不支持绘制扩展，或存在不支持的绘图内容。未截取桌面。";
                case "qt_canvas": return "未找到唯一可用的 Qt 场景画布，或画布内容无法校验。没有改截整窗。";
                case "code_pixels": return "未获得 VS Code 有效窗口画面。请在获准读取后查看本次选定的临时文档。未截取桌面。";
                case "code_close": return "原文档未确认关闭，已中止重开。";
                case "code_dirty": return "请先保存当前文件，再切换文件或提交运行。";
                case "code_verify": return "文档内容核验失败，未确认写入。";
                case "code_edit": return "VS Code 未确认操作。请重新读取当前文档，不要重复提交。";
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
                case "verification_unavailable": return "独立浏览器遇到网站真人验证，暂不支持在此模式接管。已停止读取和操作，请勿重复提交。";
                case "verification_scope": return "百度跳转到安全验证页，本次未授权验证站点。请在新任务中由本人确认范围。";
                case "verification_required": return "请本人在轻境任务画面点「本人验证」，完成后点「恢复助手」。助手不能读取或操作验证页。";
                case "verification_left": return "已离开验证页，请核对页面并恢复助手。";
                case "navigation": return "页面无法打开。请确认已列入本次 HTTPS 站点，网络及代理可用。";
                case "proxy_required": return "站点解析为代理虚拟地址，无法直连。若信任本机代理，请重新选择浏览器并勾选「本次使用本机 HTTP 代理」。";
                case "timeout": return "应用响应超时，结果未确认。请核对任务状态后再试。";
                case "unsupported": return "暂不支持这个程序或控件，未使用系统输入。";
                case "window": return "未找到任务内可用窗口。程序可能已退出、转交其他实例或不支持后台运行。";
                case "frame_size": return "窗口图像尺寸超限。每边需在 20 到 4096 像素之间，总计最多 440 万像素。未改变窗口或截取桌面。";
                case "frame_bytes": return "图像压缩后仍超出传输上限。未返回旧图或截取桌面。";
                case "pixels": return "程序没有绘出有效画面。可尝试读取控件或切换窗口，未截取桌面。";
                case "frame_pixels": return "截图后窗口的像素发生变化。请等画面稳定后重新取图，未发送操作。";
                case "frame_bounds": return "窗口位置或尺寸发生变化，请重新取图。";
                case "frame_target": return "提交时目标控件已变化或失效，未发送操作。";
                case "frame_changed": return "画面已变化、已使用或已超过 60 秒。请重新取图并核对目标。";
                case "menu": return "菜单项已过期、被禁用或不支持。请重新读取菜单，未执行命令。";
                case "key_target": return "按键目标、文本或选区已经变化，请重新列出可用目标。";
                case "key": return "该目标不支持这个键。未模拟系统输入。";
                case "overview": return "窗口总览没有可用画面。可以列出窗口，逐个查看控件。";
                case "press_target": return "本次未按下。控件可能被遮挡、重名或无法核实。请重新读取控件清单并核对目标，无法确认时停止。";
                case "point": return "请选择同一可用画布内的位置。不能跨控件拖动、操作窗口边框或直接点选输入框。";
                case "requires_scroll": return "控件在当前网页视口外。请先确认翻页授权，滚动至可见位置后重新读取控件清单。";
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
        void Open(int index,Func<bool> confirm=null);
        int Scroll(int percent,Func<bool> confirm=null);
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
