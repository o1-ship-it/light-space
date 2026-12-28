using System;
using System.Linq;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    // Local-only read probe. Keep counts and outcome, never the contents of
    // a field or title. An advertised action is not a successful operation.
    internal sealed class ApplicationCheck
    {
        internal string Identity, Windows, Image, Controls, Pointer, Next, ImageError, Keys, Menu;
        internal bool Located, Rendered, Readable, CanTry, MayTryPointer, HasKeys, HasMenu;

        internal static ApplicationCheck Measure(Workspace task)
        {
            if (task.Kind!=SpaceKind.Application || !task.Valid) throw new LiveFailure("scope");
            var result=new ApplicationCheck();
            result.Identity=task.IsAgent ? "LightSpaceAgent   ·   独立标准账户" : "当前账户   ·   保留你的文件权限";
            var windows=task.AppWindows();
            var selected=windows.SingleOrDefault(x=>Equals(x["selected"],true));
            result.Located=selected!=null;
            result.Windows="本次列出 "+windows.Length+" 个窗口"+(selected==null ? "，请重新选择" :
                "   ·   当前 #"+((int)selected["number"]).ToString("D2")+
                (Equals(selected["primary_process"],true) ? "   主进程" : "   子进程"));
            if (!result.Located) result.ImageError=LiveFailure.Explain("choose_window");
            result.Image="尚未确认";
            result.Controls=result.Keys=result.Menu="尚未确认";
            if (result.Located)
            {
                try
                {
                    var page=task.Inspect(0);
                    var controls=((object[])page["controls"]).Cast<Map>().ToArray();
                    int edits=controls.Count(c=>Equals(c["action"],"set_text"));
                    bool text=!String.IsNullOrWhiteSpace((string)page["text"]);
                    result.Readable=text || controls.Length!=0;
                    result.CanTry=controls.Length!=0;
                    result.Controls=(!text ? "无正文" : "有正文") + "   ·   可填 "+edits+
                        " 项   ·   可调用 "+(controls.Length-edits)+" 项"+(page.ContainsKey("layout") ? "  ·  有位置示意" : "")+(Equals(page["truncated"],true) ? "   ·   部分" : "");
                }
                catch(LiveFailure ex) { result.Controls="未读到控件   ·   "+ex.Code; }
                if ((task.Available & Rights.Keyboard)==0) result.Keys="此任务只读";
                else
                {
                    try
                    {
                        var keys=task.KeyTargets();
                        int edits=keys.Count(item=>Equals(item["role"],"text"));
                        result.HasKeys=keys.Length!=0;
                        result.Keys=result.HasKeys ? "原生编辑框 "+edits+" 个  ·  导航目标 "+(keys.Length-edits)+" 个" :
                            "未列出按键目标，仍可尝试「操作控件」";
                    }
                    catch(LiveFailure ex) { result.Keys="无法核对按键目标   ·   "+ex.Code; }
                }
                if ((task.Available & Rights.Menu)==0) result.Menu="此任务只读";
                else
                {
                    try
                    {
                        int commands=task.MenuCommands().Length;
                        result.HasMenu=commands!=0;
                        result.Menu=result.HasMenu ? "已列出 "+commands+" 项标准菜单命令" : "未列出可用的标准菜单命令";
                    }
                    catch(LiveFailure ex) { result.Menu="无法核对菜单   ·   "+ex.Code; }
                }
                try
                {
                    var frame=task.Capture();
                    result.Rendered=true;
                    result.Image=frame.Width+" × "+frame.Height+"   ·   "+frame.Quality;
                }
                catch(LiveFailure ex)
                {
                    result.ImageError=ex.Message;
                    result.Image=ex.Code=="pixels" ? "没有可靠的像素   ·   未截取桌面" : "本次未取得画面   ·   "+ex.Code;
                }
            }
            bool enabled=(task.Available & Rights.Pointer)!=0;
            result.MayTryPointer=enabled && result.Rendered;
            result.Pointer=!enabled ? "未开启" : !result.Rendered ? "没有有效画面，不能操作" :
                "本机已开启   ·   未执行任何动作";
            result.Next=!result.Located ? "回到工作台，点「切换窗口」重新选择目标。" :
                result.CanTry ? "可在「操作控件」中核对清单。执行后再读一次，检查实际结果。" :
                result.HasKeys || result.HasMenu ? "可查看列出的按键或菜单，先核对目标再决定是否操作。" :
                result.MayTryPointer ? "可在「画面操作」中手动核对目标。自绘区域可能不接受消息。" :
                result.Rendered ? "可以查看画面。想试点选或拖动，需在启动时先单独开启。" :
                result.Readable ? "仍可读取部分文字。请勿在没有有效画面时盲点。" :
                "可切换至程序的其他窗口。仍无内容时请停止任务。";
            return result;
        }
    }
}
