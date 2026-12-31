using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Windows.Automation;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal sealed partial class NativeSurface
    {
        private const string Selected="已选中", Unselected="未选中", Partial="部分选中";

        private static bool IntegerMessage(IntPtr h,uint message,int parameter,out int result)
        {
            IntPtr reply;
            bool ok=SendMessageTimeout(h,message,new IntPtr(parameter),(string)null,0x23,400,out reply)!=IntPtr.Zero;
            result=unchecked((int)reply.ToInt64());
            return ok;
        }

        // Owner-drawn WinForms checkboxes have the same BUTTON class and style
        // as ordinary buttons. Query their own provider, never guess by name.
        private static string ButtonState(IntPtr h,int style,out string role)
        {
            role="button";
            int kind=style & 15;
            if (kind==2 || kind==3 || kind==4 || kind==5 || kind==6 || kind==9)
            {
                int state;
                if (!IntegerMessage(h,0xf0,0,out state) || state<0 || state>2) return "";
                role=kind==4 || kind==9 ? "option" : "checkbox";
                return state==0 ? Unselected : state==1 ? Selected : Partial;
            }
            if (kind!=11) return "";
            try
            {
                uint pid;
                var node=AutomationElement.FromHandle(h);
                if (DesktopNative.GetWindowThreadProcessId(h,out pid)==0 ||
                    node.Current.ProcessId!=pid || node.Current.NativeWindowHandle!=h.ToInt32() ||
                    node.Current.IsPassword) return "";
                object p;
                if (node.Current.ControlType==ControlType.CheckBox &&
                    node.TryGetCurrentPattern(TogglePattern.Pattern,out p))
                {
                    var state=((TogglePattern)p).Current.ToggleState;
                    role="checkbox";
                    return state==ToggleState.On ? Selected : state==ToggleState.Off ? Unselected : Partial;
                }
                if (node.Current.ControlType==ControlType.RadioButton &&
                    node.TryGetCurrentPattern(SelectionItemPattern.Pattern,out p))
                {
                    var state=((SelectionItemPattern)p).Current.IsSelected;
                    role="option";
                    return state ? Selected : Unselected;
                }
            }
            catch (Exception) { }
            return "";
        }

        private sealed class Choices
        {
            internal IntPtr Parent;
            internal int SelectedIndex;
            internal bool Combo;
            internal string[] Labels;
            internal bool Same(Choices other)
            {
                return other!=null && Parent==other.Parent && Combo==other.Combo &&
                    SelectedIndex==other.SelectedIndex && Labels.SequenceEqual(other.Labels);
            }
        }

        private static bool SimpleChoices(string type,int style)
        {
            // Only standard single-select, string-backed choices. No editable
            // combo, owner-drawn / virtual collection or multi-select list.
            return TypeIs(type,"ListBox") && (style & (8|16|32|0x800|0x2000|0x4000))==0 ||
                TypeIs(type,"ComboBox") && (style & (3|16|32))==3;
        }

        // Use provider labels instead of a variable-size LB_GETTEXT/CB_GETLBTEXT
        // cross-process buffer. Only the published list items of this exact
        // control are read, never an arbitrary popup or a text entry field.
        private Choices ReadChoices(IntPtr h,bool combo,Stopwatch clock,int watchIndex,out AutomationElement watch)
        {
            watch=null;
            int count,selected;
            uint pid;
            if (!IntegerMessage(h,combo ? 0x146u : 0x18bu,0,out count) || count<1 || count>64 ||
                !IntegerMessage(h,combo ? 0x147u : 0x188u,0,out selected) || selected < -1 || selected>=count ||
                DesktopNative.GetWindowThreadProcessId(h,out pid)==0) return null;
            var node=AutomationElement.FromHandle(h);
            var walker=TreeWalker.ControlViewWalker;
            if (node.Current.ProcessId!=pid || node.Current.NativeWindowHandle!=h.ToInt32() ||
                node.Current.IsPassword || node.Current.ControlType!=(combo ? ControlType.ComboBox : ControlType.List)) return null;
            if (combo)
            {
                node=walker.GetFirstChild(node);
                if (node==null || node.Current.ProcessId!=pid || node.Current.IsPassword ||
                    node.Current.ControlType!=ControlType.List) return null;
            }
            var list=new Choices { Parent=GetAncestor(h,1), SelectedIndex=selected, Combo=combo, Labels=new string[count] };
            var item=walker.GetFirstChild(node);
            for (int i=0;i<count;i++)
            {
                if (clock.ElapsedMilliseconds>3000 || item==null || item.Current.ProcessId!=pid ||
                    item.Current.ControlType!=ControlType.ListItem || item.Current.IsPassword) return null;
                string name=item.Current.Name;
                if (String.IsNullOrWhiteSpace(name) || name.Length>120 || name.Any(Char.IsControl)) return null;
                list.Labels[i]=name;
                if (i==watchIndex) watch=item;
                if (i+1<count) item=walker.GetNextSibling(item);
            }
            return list.Labels.Distinct().Count()==count ? list : null;
        }

        private bool AddChoices(IntPtr h,string type,int style,List<Map> items,StringBuilder text,Stopwatch clock)
        {
            if (!Tag(h)) return false;
            Choices list;
            AutomationElement ignored;
            try { list=ReadChoices(h,TypeIs(type,"ComboBox"),clock,-1,out ignored); }
            catch (Exception) { return false; }
            if (list==null || !Tagged(h) || !EnabledControl(h) || GetAncestor(h,1)!=list.Parent ||
                list.Parent!=window && !IsChild(window,list.Parent) || !Tag(list.Parent)) return false;
            for (int i=0;i<list.Labels.Length;i++)
            {
                if (items.Count>=LiveCommon.MaxControls || text.Length>480000) return false;
                string name=list.Labels[i], state=i==list.SelectedIndex ? Selected : Unselected;
                text.AppendLine(name).AppendLine(state);
                var id=Guid.NewGuid().ToString("N");
                controls.Add(id,new Element {Handle=h, Class=type, Style=style, Id=GetDlgCtrlID(h), Action="invoke",
                    Options=list, OptionIndex=i});
                items.Add(new Map {{"control_id",id},{"action","invoke"},{"role","option"},{"name",name},{"value",state}});
            }
            return true;
        }

        private bool ChoiceBound(Element target)
        {
            IntPtr h=target.Handle, parent=target.Options.Parent;
            return (application.QtWidgets || SameWindowTitle(target.DocumentTitle)) &&
                Tagged(h) && EnabledControl(h) && SameControlLocation(target) &&
                GetAncestor(h,1)==parent && Tagged(parent) && (parent==window || IsChild(window,parent)) &&
                IsWindowEnabled(parent) && ClassOf(h)==target.Class && GetWindowLong(h,-16)==target.Style &&
                GetDlgCtrlID(h)==target.Id;
        }

        private void SelectChoice(Element target)
        {
            IntPtr h=target.Handle;
            int index=target.OptionIndex;
            var prior=target.Options;
            var clock=Stopwatch.StartNew();
            AutomationElement watch;
            try
            {
                if (!ChoiceBound(target) || !prior.Same(ReadChoices(h,prior.Combo,clock,index,out watch))) throw new LiveFailure("stale");
            }
            catch (Exception) { throw new LiveFailure("stale"); }
            Confirm();
            Check();
            int selected,count;
            uint current=prior.Combo ? 0x147u : 0x188u;
            try
            {
                if (!ChoiceBound(target) || !IntegerMessage(h,current,0,out selected) || selected!=prior.SelectedIndex ||
                    !IntegerMessage(h,prior.Combo ? 0x146u : 0x18bu,0,out count) || count!=prior.Labels.Length ||
                    watch==null || watch.Current.IsPassword || watch.Current.Name!=prior.Labels[index] || !ChoiceBound(target))
                    throw new LiveFailure("stale");
            }
            catch (Exception) { throw new LiveFailure("stale"); }
            if (selected==index) return;
            // CB_SETCURSEL / LB_SETCURSEL do not cause CBN_SELCHANGE /
            // LBN_SELCHANGE. Notify this exact parent once after selection.
            int changed;
            Confirm();
            if (!ChoiceBound(target)) throw new LiveFailure("stale");
            if (!IntegerMessage(h,prior.Combo ? 0x14eu : 0x186u,index,out changed) || changed!=index ||
                !ChoiceBound(target) || !IntegerMessage(h,current,0,out selected) || selected!=index)
                throw new LiveFailure("result");
            IntPtr reply;
            if (prior.Combo || (target.Style & 1)!=0)
            {
                ConfirmNextStep();
                if (!ChoiceBound(target) || SendMessageTimeout(prior.Parent,0x111,
                    new IntPtr(0x10000 | (target.Id & 0xffff)),h,0x23,1000,out reply)==IntPtr.Zero)
                    throw new LiveFailure("result");
            }
            try
            {
                var after=ReadChoices(h,prior.Combo,Stopwatch.StartNew(),-1,out watch);
                if (!ChoiceBound(target) || after==null || after.SelectedIndex!=index ||
                    !prior.Labels.SequenceEqual(after.Labels)) throw new LiveFailure("result");
            }
            catch (Exception) { throw new LiveFailure("result"); }
        }
    }
}
