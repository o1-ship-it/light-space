using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal sealed partial class NativeSurface
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MenuHeader
        {
            internal uint Size, Mask, Style, Height;
            internal IntPtr Background;
            internal uint Help;
            internal UIntPtr Data;
        }

        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        private struct MenuEntry
        {
            internal uint Size, Mask, Type, State, Id;
            internal IntPtr Sub, Checked, Unchecked, Data, Text;
            internal uint Length;
            internal IntPtr Bitmap;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetMenu(IntPtr h);
        [DllImport("user32.dll")] private static extern bool GetMenuInfo(IntPtr h,ref MenuHeader data);
        [DllImport("user32.dll")] private static extern int GetMenuItemCount(IntPtr h);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern bool GetMenuItemInfo(IntPtr h,uint pos,bool byPosition,ref MenuEntry data);
        [DllImport("user32.dll",EntryPoint="PostMessageW")]
        private static extern bool PostCommand(IntPtr h,uint msg,IntPtr w,IntPtr l);

        private sealed class MenuCommand
        {
            internal IntPtr Window, Main, Parent;
            internal uint Number, Position, State;
            internal string Label, Title, Shortcut, WidgetTicket;
            internal readonly Stopwatch Age=Stopwatch.StartNew();
            internal bool Same(MenuCommand other)
            {
                return Window==other.Window && Main==other.Main && Parent==other.Parent && Number==other.Number &&
                    Position==other.Position && State==other.State && Label==other.Label && Title==other.Title &&
                    Shortcut==other.Shortcut;
            }
        }
        private readonly Dictionary<string,MenuCommand> menuTargets=new Dictionary<string,MenuCommand>();

        // A menu accelerator is only an untrusted hint, never a dispatch
        // target. Resolve it through a newly listed, approved menu token.
        internal static string MenuShortcut(string raw)
        {
            int tab=raw.IndexOf('\t');
            if (tab<1 || tab!=raw.LastIndexOf('\t')) return "";
            string chord=raw.Substring(tab+1).Trim().Replace(" ","").ToLowerInvariant();
            if (chord.StartsWith("shift+ctrl+",StringComparison.Ordinal))
                chord="ctrl+shift+"+chord.Substring(11);
            string prefix=chord.StartsWith("ctrl+shift+",StringComparison.Ordinal) ? "ctrl+shift+" : "ctrl+";
            if (!chord.StartsWith(prefix,StringComparison.Ordinal) || chord.Length!=prefix.Length+1) return "";
            char key=chord[prefix.Length];
            if (key<'a' || key>'z' || key=='c' || key=='x' || key=='v') return "";
            return chord;
        }

        // Read the selected window's standard application menu. Do not open
        // menus, initialize dynamic popups or query the desktop/system menu.
        private sealed class MenuSnapshot
        {
            private readonly List<MenuCommand> entries=new List<MenuCommand>();
            private readonly HashSet<IntPtr> visited=new HashSet<IntPtr>();
            private readonly Dictionary<uint,int> counts=new Dictionary<uint,int>();
            private readonly Stopwatch watch=Stopwatch.StartNew();
            private int total;
            private IntPtr buffer;

            internal MenuCommand[] Read(IntPtr h,IntPtr main,string title)
            {
                buffer=Marshal.AllocHGlobal(514);
                try
                {
                    Scan(h,main,main,title,"",0,true);
                    return entries.Where(x=>counts[x.Number]==1)
                        .GroupBy(x=>x.Label,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()==1)
                        .Select(g=>g.Single()).Take(192).ToArray();
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }

            private void Scan(IntPtr h,IntPtr main,IntPtr menu,string title,string path,int depth,bool active)
            {
                var header=new MenuHeader { Size=(uint)Marshal.SizeOf(typeof(MenuHeader)),Mask=0x10 };
                if (depth>=9 || !visited.Add(menu) || !GetMenuInfo(menu,ref header)) throw new LiveFailure("menu");
                // MNS_NOTIFYBYPOS uses a different dispatch protocol.
                active=active && (header.Style & 0x08000000)==0;
                int count=GetMenuItemCount(menu);
                if (count<0 || count>512-total) throw new LiveFailure("menu");
                total+=count;
                for(uint i=0;i<count;i++)
                {
                    var row=new MenuEntry {Size=(uint)Marshal.SizeOf(typeof(MenuEntry)),Mask=0x147,Text=buffer,Length=256};
                    if (watch.ElapsedMilliseconds>1500 || !GetMenuItemInfo(menu,i,true,ref row) || row.Length>255)
                        throw new LiveFailure("menu");
                    string raw=Marshal.PtrToStringUni(buffer,(int)row.Length);
                    string caption=raw.Replace("\t","    ").Trim();
                    bool available=active && row.Length>0 && row.Length<255 && (row.State&3)==0 &&
                        (row.Type & (0x800|0x100|4))==0 && caption.Length>0 && Operation.ProgramText(caption,240) &&
                        !caption.Any(Char.IsControl);
                    string label=path.Length==0 ? caption : path+"  ›  "+caption;
                    if(row.Sub!=IntPtr.Zero) { Scan(h,main,row.Sub,title,label,depth+1,available); continue; }
                    int previous;
                    counts.TryGetValue(row.Id,out previous);
                    counts[row.Id]=previous+1;
                    if (!available || row.Id==0 || row.Id>=0xf000 || label.Length>240) continue;
                    entries.Add(new MenuCommand { Window=h,Title=title,Main=main,Parent=menu,
                        Position=i,Label=label,Number=row.Id,State=row.State,Shortcut=MenuShortcut(raw) });
                }
            }
        }

        private MenuCommand[] ReadWidgetCommands()
        {
            if (!application.QtWidgets || !ClientDrawing() || !IsWindowEnabled(window)) return new MenuCommand[0];
            var title=TextOf(window,160);
            var answer=ManagedFrames.WidgetMenu(desktop,window,application.PrimaryPid,null,null);
            var reply=Wire.Decode(answer);
            AgentProtocol.Keys(reply,"items");
            var unique=new HashSet<string>();
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var commands=Array.ConvertAll(AgentProtocol.Items(reply["items"],192),value=>{
                var row=value as Map;
                AgentProtocol.Keys(row,"ticket","label","hint","checked");
                var token=AgentProtocol.Text(row["ticket"],32);
                var caption=AgentProtocol.Text(row["label"],240);
                var shortcut=AgentProtocol.Text(row["hint"],72);
                AgentProtocol.Check(LiveCommon.IsId(token) && unique.Add(token) && names.Add(caption) &&
                    !String.IsNullOrWhiteSpace(caption) && !caption.Any(Char.IsControl) &&
                    Operation.ProgramText(caption,240) && !shortcut.Any(Char.IsControl));
                return new MenuCommand {Window=window, WidgetTicket=token, Title=title, Label=caption,
                    State=AgentProtocol.Flag(row["checked"]) ? 8u : 0u, Shortcut=MenuShortcut("x\t"+shortcut)};
            });
            Check();
            if (!ClientDrawing() || !IsWindowEnabled(window) || TextOf(window,160)!=title)
                throw new LiveFailure("menu");
            return commands;
        }

        private void InvokeWidgetMenu(MenuCommand item)
        {
            Action validate=delegate {
                Check();
                if (readOnly || item.Window!=window || item.Age.ElapsedMilliseconds>60000 ||
                    !application.QtWidgets || !ClientDrawing() || !IsWindowEnabled(window) ||
                    TextOf(window,160)!=item.Title) throw new LiveFailure("menu");
                Confirm();
            };
            validate();
            var reply=ManagedFrames.WidgetMenu(desktop,window,application.PrimaryPid,item.WidgetTicket,validate);
            if (reply=="stale") throw new LiveFailure("menu");
            if (reply!="queued") throw new LiveFailure("result");
        }

        private MenuCommand[] ReadCommands()
        {
            Check();
            if (readOnly) throw new LiveFailure("scope");
            if (application.QtWidgets) return ReadWidgetCommands();
            var main=GetMenu(window);
            if(main==IntPtr.Zero || !IsWindowEnabled(window)) return new MenuCommand[0];
            string title=SelectionTitle(window);
            var list=new MenuSnapshot().Read(window,main,title);
            Check();
            if (!IsWindowEnabled(window) || GetMenu(window)!=main || !SameWindowTitle(title))
                throw new LiveFailure("menu");
            return list;
        }

        internal Map[] MenuCommands()
        {
            menuTargets.Clear();
            return Array.ConvertAll(ReadCommands(),entry=>{
                string id=Guid.NewGuid().ToString("N");
                menuTargets.Add(id,entry);
                return new Map {{"command_id",id},{"label",entry.Label},{"shortcut",entry.Shortcut},{"checked",(entry.State&8)!=0}};
            });
        }

        internal void InvokeMenu(string id)
        {
            MenuCommand item;
            if (!menuTargets.TryGetValue(id,out item)) throw new LiveFailure("menu");
            menuTargets.Clear();
            Clear();
            Disarm();
            if (item.WidgetTicket!=null) { InvokeWidgetMenu(item); return; }
            if (item.Age.ElapsedMilliseconds>60000 || !ReadCommands().Any(item.Same)) throw new LiveFailure("menu");
            Confirm();
            Check();
            if (item.Age.ElapsedMilliseconds>60000 || item.Window!=window || GetMenu(window)!=item.Main ||
                !IsWindowEnabled(window) || !ReadCommands().Any(item.Same)) throw new LiveFailure("menu");
            Confirm();
            Check();
            // After potentially slow title/structure reads and the last grant
            // check, recheck the leaf without a synchronous call to the app.
            var row=new MenuEntry {Size=(uint)Marshal.SizeOf(typeof(MenuEntry)),Mask=0x107};
            if (!SameWindowTitle(item.Title) || item.Age.ElapsedMilliseconds>60000 ||
                GetMenu(window)!=item.Main || !IsWindowEnabled(window) ||
                !GetMenuItemInfo(item.Parent,item.Position,true,ref row) || row.Id!=item.Number ||
                row.State!=item.State || row.Sub!=IntPtr.Zero || (row.Type & (0x800|0x100|4))!=0)
                throw new LiveFailure("menu");
            // Use only the current enabled entry, never an ID from a client.
            // A command may open a modal dialog, so report queuing only.
            if (!PostCommand(window,0x111,new IntPtr(item.Number),IntPtr.Zero)) throw new LiveFailure("result");
        }
    }

    internal sealed partial class RemoteSurface
    {
        internal Map[] MenuCommands()
        {
            var reply=Request(new Map {{"op","menu_list"}});
            AgentProtocol.Keys(reply,"ok","commands");
            return Array.ConvertAll(AgentProtocol.Items(reply["commands"],192),value=>{
                var row=value as Map;
                AgentProtocol.Keys(row,"command_id","label","shortcut","checked");
                string shortcut=AgentProtocol.Text(row["shortcut"],12);
                AgentProtocol.Check(shortcut.Length==0 || shortcut==NativeSurface.MenuShortcut("x\t"+shortcut));
                AgentProtocol.Check(LiveCommon.IsId(row["command_id"] as string));
                string caption=AgentProtocol.Text(row["label"],240);
                AgentProtocol.Check(caption.Length!=0 && !caption.Any(Char.IsControl) && Operation.ProgramText(caption,240));
                AgentProtocol.Flag(row["checked"]);
                return row;
            });
        }

        internal void InvokeMenu(string id,Func<bool> confirm)
        {
            if (!LiveCommon.IsId(id)) throw new LiveFailure("menu");
            AgentProtocol.Keys(Request(new Map {{"op","menu_invoke"},{"command_id",id}},confirm),"ok");
        }
    }
}
