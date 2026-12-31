using System;
using System.Linq;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace LightSpace
{
    // Test assembly only. The production connector and worker do not accept
    // scripts or arbitrary pages from callers. Use a disposable local data: page.
    internal sealed partial class WebSurface
    {
        private static Map[] TestItems(Map view) { return ((object[])view["controls"]).Cast<Map>().ToArray(); }
        private static string TestControl(Map snapshot, string name)
        {
            return (string)TestItems(snapshot).Single(c => Equals(c["name"], name))["control_id"];
        }

        private void MustRefuse(string id, string reason)
        {
            try { Act(id, "set_text", "blocked"); }
            catch (LiveFailure ex) { if (ex.Code == reason) return; throw; }
            throw new InvalidOperationException("Unexpected acceptance of modified control");
        }

        private static Map TestItem(Map snapshot, string name)
        {
            var item = TestItems(snapshot).SingleOrDefault(c => Equals(c["name"], name));
            if (item == null) throw new InvalidOperationException("Missing fixture control " + name);
            return item;
        }

        private void State(string name, string role, string expected)
        {
            var item = TestItem(Inspect(0),name);
            if (!Equals(item["role"],role) || !Equals(item["value"],expected))
                throw new InvalidOperationException("Bad state for " + name);
        }

        private void Press(string name)
        {
            Act(TestControl(Inspect(0),name),"invoke","");
        }

        private void Cannot(string id, string action, string value, string error)
        {
            try { Act(id,action,value); }
            catch (LiveFailure e) { if (e.Code == error) return; throw; }
            throw new InvalidOperationException("Accepted out-of-scope, stale or rolled-back form control");
        }

        private void FormChecks()
        {
            // This partial class is linked into the check build only. The fixture is a
            // local data page in a fresh browser, with no external destination.
            Script(@"function(){
                document.body.innerHTML=`
                    <select id='day' aria-label='时段'>
                     <option value='am'>上午</option><option value='pm'>下午</option>
                     <option value='no' hidden>隐藏选项</option>
                     <option value='css' style='display:none'>隐藏样式</option>
                     <optgroup disabled label='未开放'><option value='later'>不可用</option></optgroup>
                    </select>
                    <select id='books' multiple aria-label='书目'>
                     <option selected value='one'>甲</option><option value='two'>乙</option>
                    </select>
                    <select aria-label='重复'><option value='x'>东</option><option value='x'>西</option></select>
                    <input type=checkbox aria-label='勾选'><input type=checkbox id='mixed' aria-label='部分勾选'>
                    <input type=checkbox id='veto' aria-label='拒绝更改'>
                    <input type=radio name='group1' aria-label='甲组' checked>
                    <input type=radio name='group1' aria-label='乙组'>
                    <div role=switch id='power' aria-label='电源' aria-checked=false></div>
                    <button type=button aria-pressed='false' id='pin'>置顶</button>
                    <div role=combobox aria-label='展开城市' aria-expanded=false aria-controls='cities'></div>
                    <div id=cities hidden><div role=option aria-label='添加杭州' aria-selected=false></div></div>
                    <div role=tab aria-label='标签' aria-selected=false></div>
                    <div role=checkbox id='later' aria-checked=false aria-label='延迟确认'></div>
                    <div role=switch aria-checked=true aria-label='不发生变化'></div>
                    <button type=button aria-pressed='true' aria-disabled='TRUE'>禁止按钮</button>
                    <input type='password' role='checkbox' aria-label='禁止密码' value='SECRET'>
                    <input type='hidden' value='HTML_SECRET'>
                    <span hidden>HIDDEN_SECRET</span>
                    <span style='display:none'>CSS_SECRET</span>
                    <span style='opacity:0'>OPACITY_SECRET</span>
                    <textarea hidden>TEXTAREA_SECRET</textarea>
                    <span aria-hidden='true'>ARIA_SECRET</span>
                    <button type=button>公开标签<span style='opacity:0'>LABEL_SECRET</span></button>
                    <input type='text' autocomplete='one-time-code' aria-label='禁止验证码'>
                    <input type='file' role='button' aria-label='禁止文件'>
                    <input type=text style='-webkit-text-security:square' aria-label='禁止掩码'>
                    <select autocomplete=cc-exp-month aria-label='禁止支付'><option>禁止支付</option></select>
                    <button role=switch aria-label='禁止只读' aria-checked='true' aria-readonly='true'></button>
                    <input hidden type='checkbox' aria-label='禁止隐藏'>
                    <input id='guarded' aria-label='忽略更改'>
                    <div inert><select aria-label='禁止惰性'><option>禁止惰性</option></select></div>
                    <div aria-hidden='true'><input type=checkbox aria-label='禁止容器'></div>
                    <a href='javascript:void(0)' role=button>禁止脚本跳转</a>
                    <a href='https://example.invalid/' role=checkbox aria-checked=false>禁止未授权地址</a>
                    <form action='https://example.invalid/'><button>禁止提交</button></form>`;
                for (const n of document.querySelectorAll('div[role]')) { n.textContent=n.getAttribute('aria-label'); }
                const field=id=>document.getElementById(id);
                field('mixed').indeterminate=true;
                field('veto').onclick=e=>e.preventDefault();
                field('guarded').oninput=e=>e.target.value='reverted';
                field('power').onclick=e=>e.target.setAttribute('aria-checked','true');
                field('pin').onclick=e=>e.target.setAttribute('aria-pressed','true');
                document.querySelector('div[role=combobox]').onclick=e=>{
                    e.target.setAttribute('aria-expanded','true');field('cities').hidden=false;
                };
                document.querySelector('div[role=option]').onclick=e=>e.target.setAttribute('aria-selected','true');
                field('later').onclick=e=>setTimeout(()=>e.target.setAttribute('aria-checked','true'),40);
                document.querySelector('div[role=tab]').onclick=e=>e.target.setAttribute('aria-selected','true');
                globalThis.changeLog=[];
                field('day').oninput=()=>changeLog.push('i');
                field('day').onchange=()=>changeLog.push('c');
                return 'ok';
            }");
            var first = Inspect(0);
            foreach(var marker in new[]{"隐藏选项","隐藏样式","OPACITY_SECRET","CSS_SECRET","HIDDEN_SECRET","TEXTAREA_SECRET","SECRET"})
                if (((string)first["text"]).Contains(marker))throw new InvalidOperationException("Hidden page content in text: "+marker);
            if (TestItems(first).Any(c => ((string)c["name"]).Contains("禁止") ||
                ((string)c["name"]).Contains("隐藏") || ((string)c["name"]).Contains("不可用") ||
                ((string)c["value"]).Contains("SECRET")))
                throw new InvalidOperationException("Returned a hidden, disabled, credential or out-of-scope action");
            TestControl(first,"公开标签");
            if(TestItems(first).Any(c=>Equals(c["name"],"添加杭州")))throw new InvalidOperationException("Hidden option");
            Press("展开城市");
            State("展开城市","combobox","true");
            Press("添加杭州");
            State("添加杭州","option","true");
            State("时段","select","am | pm");
            State("时段 · 上午","option","true");
            Press("时段 · 下午");
            State("时段 · 下午","option","true");
            if (Script("function(){return changeLog.join('');}")!="ic")
                throw new InvalidOperationException("Changed a select without exactly one input/change pair");
            Act(TestControl(Inspect(0),"时段"),"set_text","am");
            State("时段 · 上午","option","true");
            Act(TestControl(Inspect(0),"时段"),"set_text","下午");
            State("时段 · 下午","option","true");
            foreach (var value in new[]{"no","css","later","wrong"})
                Cannot(TestControl(Inspect(0),"时段"),"set_text",value,"scope");
            Cannot(TestControl(Inspect(0),"重复"),"set_text","x","scope");
            Press("重复 · 西");
            State("重复 · 西","option","true");
            Press("书目（多选） · 乙");
            State("书目（多选） · 乙","checkbox","true");
            State("书目（多选） · 甲","checkbox","true");
            Press("书目（多选） · 甲");
            State("书目（多选） · 乙","checkbox","true");
            State("书目（多选） · 甲","checkbox","false");
            State("部分勾选","checkbox","mixed");
            Press("部分勾选");
            State("部分勾选","checkbox","true");
            Press("勾选");
            State("勾选","checkbox","true");
            Press("乙组");
            State("甲组","radio","false");
            State("乙组","radio","true");
            Press("电源");
            State("电源","switch","true");
            Press("置顶");
            State("置顶","toggle","true");
            Press("标签");
            State("标签","tab","true");
            Press("延迟确认");
            State("延迟确认","checkbox","true");
            Cannot(TestControl(Inspect(0),"拒绝更改"),"invoke","","result");
            Cannot(TestControl(Inspect(0),"不发生变化"),"invoke","","result");
            Cannot(TestControl(Inspect(0),"忽略更改"),"set_text","test","result");
            var replaced = TestControl(Inspect(0),"时段 · 上午");
            Script("function(){let a=document.querySelector('#day option');a.replaceWith(a.cloneNode(true));return 'ok';}");
            Cannot(replaced,"invoke","","stale");
            var relabelled = TestControl(Inspect(0),"时段");
            Script("function(){document.querySelector('#day option').text='changed';return 'ok';}");
            Cannot(relabelled,"set_text","am","stale");
            var changed = TestControl(Inspect(0),"乙组");
            Script("function(){document.querySelector('input[aria-label=乙组]').name='group2';return 'ok';}");
            Cannot(changed,"invoke","","stale");
            var old = TestControl(Inspect(0),"电源");
            Script("function(){document.querySelector('#power').setAttribute('aria-checked','false');return 'ok';}");
            Cannot(old,"invoke","","stale");
            Script(@"function(){
                document.body.innerHTML='<p id=body></p><div hidden>HIDDEN_SECRET</div>';
                document.getElementById('body').textContent='文'.repeat(11999)+'🌊尾';
                return 'ok';
            }");
            var chunk = Inspect(0);
            if (!Equals(chunk["nextOffset"],11999) || ((string)chunk["text"]).Length!=11999 ||
                !Equals(Inspect(11999)["text"],"🌊尾"))
                throw new InvalidOperationException("Rendered document pagination split a character or included hidden text");
        }

        private void ShadowChecks()
        {
            // Real page-owned elements in a fresh offline document. No
            // shadow selectors, object handles or script source enter the MCP API.
            Script(@"function(){
                document.body.innerHTML=`
                    <div id=caption>外部同名标签</div>
                    <div id=component>
                      <button slot=toolbar>投影按钮</button>
                      <button slot=hidden>HIDDEN_SLOT</button>
                      LIGHT_SECRET<input aria-label=UNPROJECTED_FIELD value=UNPROJECTED_VALUE>
                    </div>
                    <div id=closed>OPAQUE_LIGHT_SECRET</div>
                    <div id=private autocomplete='one-time-code'></div>
                    <iframe sandbox srcdoc='<button>FRAME_SECRET</button>'></iframe>`;
                const host=document.querySelector('#component');
                document.querySelector('#closed').attachShadow({mode:'closed'}).innerHTML=
                    '<button>CLOSED_SECRET</button>';
                document.querySelector('#private').attachShadow({mode:'open'}).innerHTML=
                    '<input value=STAFF_SECRET><button>OTP_SECRET</button>';
                const root=host.attachShadow({mode:'open'});
                root.innerHTML=`
                    <span id=caption>内部标签</span><input id=field aria-labelledby=caption>
                    <input type=password aria-label=LOCKED value=PASSWORD_SECRET>
                    <input autocomplete=one-time-code aria-label=OTP_SECRET>
                    <input hidden value=HIDDEN_SECRET><input disabled aria-label=DISABLED_SECRET>
                    <a href='javascript:void(0)'>非操作链接</a>
                    <div hidden>HIDDEN_TEXT</div>
                    <div id=child></div>
                    <slot name=toolbar><button>备用工具</button></slot>
                    <slot name=other><button>默认按钮</button></slot>
                    <slot name=hidden hidden></slot>
                    <output>尚未发送</output>`;
                const child=root.querySelector('#child').attachShadow({mode:'open'});
                child.innerHTML=`<span>嵌套可见文本</span><button>确认文字</button>
                    <label><input type=checkbox>记录结果</label>`;
                const result=root.querySelector('output');
                child.querySelector('button').onclick=()=>result.textContent='已确认 '+root.querySelector('#field').value;
                host.querySelector('button').onclick=()=>result.textContent='投影成功';
                host.addEventListener('input',()=>result.dataset.composed='yes');
                return 'ok';
            }");
            Scroll(0);
            var snapshot=Inspect(0);
            var raw=Wire.Encode(snapshot);
            foreach (var excluded in new[]{"SECRET","UNPROJECTED","LOCKED","HIDDEN","备用工具"})
                if (raw.Contains(excluded))throw new InvalidOperationException("Exposed private component data: "+excluded);
            if (!((string)snapshot["text"]).Contains("嵌套可见文本") || TestItems(snapshot).Length!=5)
                throw new InvalidOperationException("Missing or duplicate component controls");
            TestControl(snapshot,"默认按钮");
            Act(TestControl(snapshot,"内部标签"),"set_text","合成联调");
            State("内部标签","text","合成联调");
            if (Script("function(){return document.querySelector('#component').shadowRoot.querySelector('output').dataset.composed||'no';}")!="yes")
                throw new InvalidOperationException("The input event did not reach its host");
            Press("确认文字");
            if (!((string)Inspect(0)["text"]).Contains("已确认 合成联调"))throw new InvalidOperationException("Incomplete shadow read-back");
            Press("记录结果");
            State("记录结果","checkbox","true");
            Press("投影按钮");
            if (!((string)Inspect(0)["text"]).Contains("投影成功"))throw new InvalidOperationException("Unreachable projected control");

            var projected=TestControl(Inspect(0),"投影按钮");
            Script("function(){document.querySelector('#component button').slot='other';return 'ok';}");
            Cannot(projected,"invoke","","stale");
            TestControl(Inspect(0),"备用工具");
            var previous=TestControl(Inspect(0),"确认文字");
            Script(@"function(){
                const shade=document.createElement('div');
                shade.style='position:fixed;inset:0;background:white;z-index:1000';shade.id='shade';
                document.body.appendChild(shade);
                return 'ok';
            }");
            Cannot(previous,"invoke","","stale");
            var covered=Inspect(0);
            if(TestItems(covered).Length>0||((string)covered["text"]).Contains("嵌套可见文本"))
                throw new InvalidOperationException("Covered component exposed");
            Script("function(){document.getElementById('shade').remove();return 'ok';}");
            var underneath=TestControl(Inspect(0),"确认文字");
            Script(@"function(){
                const cover=document.createElement('div');
                cover.style='position:fixed;inset:0;background:white;z-index:1000';
                document.querySelector('#component').shadowRoot.append(cover);
                return 'ok';
            }");
            Cannot(underneath,"invoke","","stale");
            if(TestItems(Inspect(0)).Length>0)throw new InvalidOperationException("Shadow overlay failed to block controls");
            Script("function(){document.querySelector('#component').shadowRoot.lastElementChild.remove();return 'ok';}");
            var active=TestControl(Inspect(0),"内部标签");
            Script("function(){document.querySelector('#component').inert=true;return 'ok';}");
            Cannot(active,"set_text","忽略","stale");
            if(TestItems(Inspect(0)).Length>0)throw new InvalidOperationException("Inert component exposed");
            Script("function(){let h=document.querySelector('#component');h.inert=false;h.style.opacity='0';return 'ok';}");
            if(TestItems(Inspect(0)).Length>0)throw new InvalidOperationException("Transparent component exposed");
            Script("function(){let h=document.querySelector('#component');h.style.opacity='1';h.setAttribute('aria-hidden','true');return 'ok';}");
            if(TestItems(Inspect(0)).Length>0)throw new InvalidOperationException("Aria-hidden component exposed");
            Script("function(){document.querySelector('#component').removeAttribute('aria-hidden');return 'ok';}");
            State("内部标签","text","合成联调");
            var protectedId=TestControl(Inspect(0),"内部标签");
            Script("function(){document.querySelector('#component').setAttribute('autocomplete','current-password');return 'ok';}");
            Cannot(protectedId,"set_text","忽略","stale");
            if(TestItems(Inspect(0)).Length>0)throw new InvalidOperationException("Confidential host exposed");
            Script("function(){document.querySelector('#component').removeAttribute('autocomplete');return 'ok';}");
            var old=TestControl(Inspect(0),"确认文字");
            Script(@"function(){
                const child=document.querySelector('#component').shadowRoot.querySelector('#child').shadowRoot;
                const button=child.querySelector('button');
                button.replaceWith(button.cloneNode(true));return 'ok';
            }");
            Cannot(old,"invoke","","stale");
            var relocated=TestControl(Inspect(0),"内部标签");
            Script(@"function(){
                const root=document.querySelector('#component').shadowRoot;
                document.body.appendChild(document.createElement('div')).attachShadow({mode:'closed'}).append(
                    root.querySelector('#caption'),root.querySelector('#field'));
                return 'ok';
            }");
            Cannot(relocated,"set_text","忽略","stale");
            if(Wire.Encode(Inspect(0)).Contains("内部标签"))
                throw new InvalidOperationException("Relocated node in private root exposed");
            Script(@"function(){
                document.body.innerHTML='<div style=height:220vh></div><div id=below></div>';
                document.querySelector('#below').attachShadow({mode:'open'}).innerHTML=
                    '<button type=button aria-pressed=false>页尾选项</button>';
                return 'ok';
            }");
            Scroll(0);
            if(Wire.Encode(Inspect(0)).Contains("页尾选项"))throw new InvalidOperationException("Off-screen component visible");
            if(Scroll(100)<98)throw new InvalidOperationException("Cannot reach the component viewport");
            State("页尾选项","toggle","false");
            Script(@"function(){
                document.body.innerHTML='<div></div>';
                let p=document.querySelector('div');
                for(let i=0;i<14;i++)p=p.attachShadow({mode:'open'}).appendChild(document.createElement('div'));
                p.innerHTML='<button>DEEP_SECRET</button>';return 'ok';
            }");
            var deep=Inspect(0);
            if(!Equals(deep["truncated"],true)||Wire.Encode(deep).Contains("DEEP_SECRET"))
                throw new InvalidOperationException("Unbounded component traversal");
        }

        private static void ScrollChecks(WebSurface probe)
        {
            probe.Script(@"function(){
                document.body.innerHTML='<div id=label>公开输入</div><input id=first aria-labelledby=label>'+
                    '<input type=password value=secret><input type=file><input autocomplete=one-time-code>'+
                    '<input hidden><button disabled>no</button><div style=""opacity:0""><button>no</button></div>'+
                    '<select aria-label=城市><option value=ok>正常</option><optgroup disabled label=off>'+
                    '<option value=blocked>禁用</option></optgroup></select>';
                document.querySelector('#first').value='中'.repeat(230);
                for(let i=0;i<180;i++){
                    const b=document.createElement('button'); b.textContent='第'+i+'行';
                    b.style.display='block';b.onclick=()=>b.textContent='已确认';document.body.appendChild(b);
                }
                return 'ok';
            }");
            var top = probe.Inspect(0);
            var items = TestItems(top);
            if (!Equals(top["truncated"], true) || items.Length != 96 ||
                items.Count(c => Equals(c["action"], "set_text")) != 2 || items.Any(c => Equals(c["name"], "no")))
                throw new InvalidOperationException("Private, disabled or invisible controls were returned");
            TestControl(top,"城市 · 正常");
            string first = TestControl(top, "公开输入");
            // The initial 200 characters returned to the client do not change.
            probe.Script("function(){document.querySelector('#first').value+='变动';return 'ok';}");
            probe.MustRefuse(first, "stale");
            probe.MustRefuse(TestControl(probe.Inspect(0), "城市"), "scope");
            var cloned = TestControl(probe.Inspect(0), "公开输入");
            probe.Script("function(){const x=document.querySelector('#first');x.replaceWith(x.cloneNode());return 'ok';}");
            probe.MustRefuse(cloned, "stale");
            var distant=TestItems(probe.Inspect(0)).First(r=>Equals(Wire.Field(r,"requires_scroll"),true));
            probe.Cannot((string)distant["control_id"],"invoke","","requires_scroll");
            if (probe.Scroll(100) < 98) throw new InvalidOperationException("No scrolling");
            probe.Act(TestControl(probe.Inspect(0), "第179行"), "invoke", "");
            TestControl(probe.Inspect(0), "已确认");
        }

        internal static void CheckControls(string engine)
        {
            using (var probe = new WebSurface(engine, null, new string[0], null))
            {
                ScrollChecks(probe);
                probe.FormChecks();
                probe.ShadowChecks();
                Console.WriteLine("PASS {0}: nested open roots, slots, labels, protected/occluded/closed content, stale IDs, composed events and depth cap",engine);
                Console.WriteLine("PASS {0}: select labels/single/multiple, checked and ARIA states, stale targets, dispatch readback, hidden and denied controls",engine);
                Console.WriteLine("PASS {0}: scroll past 96 controls, invisible/secret inputs excluded, replaced nodes, stale values, disabled options", engine);
            }
        }
    }
}
