namespace LightSpace
{
    internal sealed partial class WebSurface
    {
        // Only visible, enabled controls in the main document. Resolve the SAME node
        // after inspection, including its accessible label, action and destination.
        private const string CommonJs = @"
            const allowed=JSON.parse(origins);
            function permit(url) {
                try {
                    const v=new URL(url,document.baseURI);
                    if(v.protocol!=='https:'||v.username||v.password||v.port)return false;
                    if(allowed!==null)return allowed.includes(v.hostname);
                    // A UI filter only. SiteRoute checks each tunnel and its DNS answers.
                    return v.href.length<=2048 && /^(?:[a-z0-9-]+\.)+[a-z][a-z0-9-]*$/i.test(v.hostname)
                        && !/\.(local|localhost|internal|lan|home\.arpa|onion)$/i.test(v.hostname);
                } catch { return false; }
            }
            const clip=(s,n)=>String(s||'').replace(/\s+/g,' ').trim().slice(0,n).replace(/[\uD800-\uDBFF]$/,'');
            // One bounded, read-only DOM pass for text and controls. Never change
            // layout, force a scroll, enter frames or attach to a closed root.
            const deadline=performance.now()+1300;
            const range=document.createRange();
            const expired=()=>performance.now()>deadline;
            const blocked='[inert],[hidden],[aria-hidden=true i],[aria-disabled=true i],[aria-readonly=true i],fieldset[disabled]';
            const confidential=el=>/password|one-time-code|cc-|username|webauthn/i.test(el.getAttribute('autocomplete')||'');
            function invisible(css){
                const mask=css.webkitTextSecurity;
                return css.display==='none'||css.visibility!=='visible'||css.contentVisibility==='hidden'||
                    Number(css.opacity)===0||mask&&mask!=='none';
            }
            // The composed path, including slots, is part of each one-use binding.
            // Reject nodes that moved into an unprojected branch or a private root.
            function placement(node){
                if(!node||!node.isConnected||node.ownerDocument!==document)return null;
                const path=[],roots=[];
                while(node&&path.length<=96){
                    if(node.nodeType===1)path.push(node);
                    if(node===document.documentElement)return {path,roots};
                    if(node.assignedSlot){node=node.assignedSlot;continue;}
                    const parent=node.parentNode;
                    if(parent instanceof ShadowRoot){
                        if(parent.mode!=='open'||parent.host.shadowRoot!==parent||roots.length>=12)return null;
                        roots.push(parent);
                        node=parent.host;
                    }else{
                        if(!parent||parent.nodeType!==1||parent.shadowRoot||
                            parent instanceof HTMLSlotElement&&parent.assignedNodes().length)return null;
                        node=parent;
                    }
                }
                return null;
            }
            // An icon can paint the centre of its button. Another action cannot
            // stand in for the button, even when its accessible label is unchanged.
            const nestedAction='a[href],button,input,select,textarea,label,summary,iframe,object,embed,'+
                'audio[controls],video[controls],[tabindex],[contenteditable],[onclick],[onpointerdown],'+
                '[onmousedown],[onkeydown],[aria-haspopup],[aria-pressed],[aria-checked],[aria-selected],'+
                '[role]:not([role=img i],[role=none i],[role=presentation i],[role=generic i])';
            // Hit-test only in the page viewport, without scrolling or injecting input.
            // A slotted node may already be the hit in its outer document.
            function exposed(el,r,place,descendants,label=false){
                const x=r.left+r.width/2,y=r.top+r.height/2;
                if(x<0||y<0||x>=innerWidth||y>=innerHeight)return false;
                let hit=document.elementFromPoint(x,y);
                for(let i=place.roots.length-1;i>=0;i--){
                    const root=place.roots[i];
                    if(hit!==root.host)continue;
                    if(typeof root.elementFromPoint!=='function')return false;
                    hit=root.elementFromPoint(x,y);
                }
                if(hit===el)return true;
                if(!descendants||!hit||!el.contains(hit))return false;
                // Reading a label that wraps its input must not require the
                // label itself to be a safe click target.
                if(label)return true;
                for(let i=0;hit&&hit!==el&&i<96;i++,hit=hit.parentElement){
                    if(hit.shadowRoot||hit.matches(nestedAction))return false;
                }
                return hit===el;
            }
            // Only the top-level document can be scrolled, and only vertically.
            // Test the entire text range, not just the first glyph of a clipped
            // line. A control's own border is not one of its clipping ancestors.
            function reachable(r,place,control=null){
                const doc=document.documentElement;
                if(!place||r.width<=0||r.height<=0||r.left<0||r.right>doc.clientWidth||
                    r.top+scrollY<0||r.bottom+scrollY>doc.scrollHeight+1)return false;
                const outside=r.top<0||r.bottom>innerHeight;
                for(const n of place.path){
                    const css=getComputedStyle(n);
                    if(outside&&(css.position==='fixed'||css.position==='sticky'||n===doc&&css.overflowY==='clip')||
                        css.clip&&css.clip!=='auto'||css.clipPath&&css.clipPath!=='none')return false;
                    if(n===control||n===doc||css.display==='contents')continue;
                    const paint=/paint|strict|content/.test(css.contain);
                    const x=paint||css.overflowX!=='visible',y=paint||css.overflowY!=='visible';
                    if(!x&&!y)continue;
                    const box=n.getBoundingClientRect();
                    const l=box.left+n.clientLeft,t=box.top+n.clientTop;
                    if(x&&(r.left<l||r.right>l+n.clientWidth)||
                        y&&(r.top<t||r.bottom>t+n.clientHeight))return false;
                }
                return true;
            }
            function visible(el,place=placement(el),listing=true,label=false){
                if(!place||el.closest(blocked)||el.getClientRects().length===0||place.path.some(confidential))return false;
                const r=el.getBoundingClientRect();
                if(r.width<=0||r.height<=0||invisible(getComputedStyle(el))||
                    el.checkVisibility&&!el.checkVisibility({checkOpacity:true,checkVisibilityCSS:true}))return false;
                if (!place.path.every(n=>!n.matches(blocked)&&!invisible(getComputedStyle(n))))return false;
                // DOM click() alone also fires on a button behind a modal.
                // Use the visible part of an ordinary or shadow control. The
                // page text remains readable. Scrolling is a separate grant.
                const left=Math.max(0,r.left),top=Math.max(0,r.top);
                const width=Math.min(innerWidth,r.right)-left,height=Math.min(innerHeight,r.bottom)-top;
                if(width<=0)return false;
                if(height<=0)return listing&&!place.roots.length&&reachable(r,place,el);
                return exposed(el,{left,top,width,height},place,true,label);
            }
            function rendered(node,component,raw){
                const start=raw.search(/\S/);
                if(start<0)return true;
                // Even a host without an accessible shadowRoot may have unrendered
                // light text. Never fall back to textContent if there is no layout.
                range.setStart(node,start);
                const place=placement(node);
                if(!place)return false;
                if(component){
                    range.setEnd(node,Math.min(raw.length,start+2));
                    const parent=place.path.find(n=>getComputedStyle(n).display!=='contents');
                    if(!parent||!exposed(parent,range.getBoundingClientRect(),place,false))return false;
                }
                range.setEnd(node,raw.trimEnd().length);
                return reachable(range.getBoundingClientRect(),place);
            }
            function sensitive(el){
                const mask=getComputedStyle(el).webkitTextSecurity;
                return el.type==='password'||el.type==='file'||
                    confidential(el)||mask&&mask!=='none';
            }
            // innerText on a container can include hidden <option>s and completely
            // transparent text. Traverse the live document without modifying its DOM.
            function safeText(root,limit,budget,visit){
                let out='',sep='',truncated=false;
                function walk(el,depth,shadows){
                    if(--budget<0||depth>96||expired()){truncated=true;return;}
                    if(el.matches('script,style,noscript,template,option,iframe,object,'+
                        'canvas,video,audio,title,desc,[hidden],[inert],[aria-hidden=true i]'))return;
                    const css=getComputedStyle(el);
                    if(invisible(css)||confidential(el))return;
                    let children=el.childNodes;
                    const shadow=el.shadowRoot;
                    if(shadow){
                        if(shadow.mode!=='open'||shadows>=12){truncated=true;return;}
                        children=shadow.childNodes;
                        ++shadows;
                    }else if(shadows&&el instanceof HTMLSlotElement){
                        // Expand one slot at a time. Flattening would skip privacy
                        // checks on intermediate slots and their ancestors.
                        const assigned=el.assignedNodes();
                        if(assigned.length)children=assigned;
                    }else if(visit)visit(el);
                    if(el.matches('textarea,select,input'))return;
                    const line=el.tagName==='BR'||css.display!=='contents'&&!css.display.startsWith('inline')&&
                        css.display!=='table-cell';
                    if(line)sep='\n';
                    const pre=css.whiteSpace.startsWith('pre')||css.whiteSpace==='break-spaces';
                    for(let i=0;i<children.length;i++){
                        if(budget<=0||expired()){truncated=true;break;}
                        if(out.length>=limit){truncated=true;if(!visit)break;}
                        const child=children[i];
                        if(child.nodeType===1){walk(child,depth+1,shadows);continue;}
                        --budget;
                        if(child.nodeType!==3||css.fontSize==='0px'||out.length>=limit)continue;
                        const raw=child.nodeValue.slice(0,limit+1);
                        if(!rendered(child,shadows,raw))continue;
                        if(!pre&&!sep&&/^\s/.test(raw))sep=' ';
                        const body=pre?raw:raw.replace(/\s+/g,' ').trim();
                        if(!body)continue;
                        out+=(out?sep:'')+body;
                        sep=!pre&&/\s$/.test(raw)?' ':'';
                        if(raw.length>limit||out.length>limit)truncated=true;
                    }
                    if(line)sep='\n';
                    else if(css.display==='table-cell'&&!sep)sep=' ';
                }
                const place=placement(root);
                if(place&&!place.path.some(n=>confidential(n)||invisible(getComputedStyle(n))||
                    n.matches('[hidden],[inert],[aria-hidden=true i]')))walk(root,0,place.roots.length);
                return {text:out.slice(0,limit).replace(/[\uD800-\uDBFF]$/,''),truncated};
            }
            function labelText(el){
                return visible(el,placement(el),true,true)?safeText(el,2048,128).text:'';
            }
            function info(el,place=placement(el)){
                if(!(el instanceof HTMLElement)||el.shadowRoot||!visible(el,place)||el.matches(':disabled')||
                    el.isContentEditable||getComputedStyle(el).pointerEvents==='none')return null;
                const tag=el.tagName,type=String(el.type||'').toLowerCase(),kind=(el.getAttribute('role')||'').toLowerCase();
                if(el.matches('input,textarea,select')&&(el.readOnly||sensitive(el)))return null;
                let action='invoke',role='button',value='',destination='',attr='',method='';
                if(tag!=='SELECT'&&el.querySelector(nestedAction))return null;
                if(tag==='A'){
                    const target=el.target||document.querySelector('base[target]')?.target;
                    if(!permit(el.href)||el.hasAttribute('download')||target&&target!=='_self')return null;
                    role='link';destination=el.href;value=new URL(destination).hostname;
                } else if(tag==='TEXTAREA'||(tag==='INPUT'&&['text','search','url','email','tel','number'].includes(type))){
                    action='set_text';role=tag==='TEXTAREA'?'textarea':type;value=clip(el.value,200);
                } else if(tag==='SELECT'){
                    role='select';action='set_text';
                } else if(tag==='INPUT'&&['checkbox','radio'].includes(type)){
                    role=type;value=type==='checkbox'&&el.indeterminate?'mixed':String(el.checked);
                } else {
                    if(tag==='INPUT'&&!['button','submit'].includes(type))return null;
                    if(tag==='OPTION'||tag==='LABEL'||place.path.some(n=>n.matches('a,label')))return null;
                    if((tag==='BUTTON'||tag==='INPUT')&&type==='submit'&&el.form){
                        const form=el.form,target=el.getAttribute('formtarget')||form.getAttribute('target')||
                            document.querySelector('base[target]')?.target;
                        destination=el.hasAttribute('formaction')?el.formAction:form.action;
                        method=el.getAttribute('formmethod')||form.method;
                        if(!permit(destination)||target&&target!=='_self'||Array.prototype.some.call(form.elements,sensitive))return null;
                        value=new URL(destination,document.baseURI).hostname;
                    }
                    if(['switch','checkbox','radio'].includes(kind)){role=kind;attr='aria-checked';}
                    else if(kind==='tab'||kind==='option'){role=kind;attr='aria-selected';}
                    else if(kind==='combobox'){role='combobox';attr='aria-expanded';}
                    else if(tag==='BUTTON'||tag==='INPUT'||kind==='button'){
                        if(el.hasAttribute('aria-pressed')){role='toggle';attr='aria-pressed';}
                        else if(el.hasAttribute('aria-expanded')){role='disclosure';attr='aria-expanded';}
                    }else return null;
                    if(attr){
                        value=(el.getAttribute(attr)||'').toLowerCase();
                        if(!['true','false','mixed'].includes(value)||destination)return null;
                    }
                }
                const label=el.labels?.length?labelText(el.labels[0]):'';
                const labelled=(el.getAttribute('aria-labelledby')||'').trim().split(/\s+/).slice(0,8)
                    .map(id=>id?labelText(el.getRootNode().getElementById(id)):'').join(' ').trim();
                const name=el.getAttribute('aria-label')||labelled||label||labelText(el)||
                    el.placeholder||el.title||(role==='button'?el.value:'')||el.name||role;
                return {role,action,name,value,destination,method,attr,type,kind,id:el.id,group:el.name,
                    controls:el.getAttribute('aria-controls')};
            }
            function listed(opt){
                if(opt.matches(':disabled')||opt.closest(blocked))return false;
                for(let n=opt;n&&n.tagName!=='SELECT';n=n.parentElement){
                    const css=getComputedStyle(n);
                    if(css.display==='none'||css.visibility!=='visible'||Number(css.opacity)===0)return false;
                }
                return true;
            }
            function choices(el){
                return Array.from(el.options,o=>({
                    node:o,selected:o.selected,active:listed(o),label:o.label,value:o.value,
                    group:o.parentElement.tagName==='OPTGROUP'?o.parentElement.label:''
                }));
            }
            function sameOptions(saved,el,selected){
                if(saved.length!==el.options.length)return false;
                return choices(el).every((o,i)=>{
                    const a=saved[i];
                    return a.node===o.node&&a.active===o.active&&a.value===o.value&&a.label===o.label&&
                        a.group===o.group&&o.selected===(selected?selected[i]:a.selected);
                });
            }
        ";
        private const string Scan = @"function(origins,offset,scanId) {" + CommonJs + @"
            const controls=[], state=[], inside=[], outside=[];
            let clipped=false, visits=0, budget=2048;
            const selectors='input,button,textarea,select,a[href],[role=button],[role=checkbox],[role=radio],'+
                '[role=switch],[role=option],[role=tab],[role=combobox]';
            const body=safeText(document.body,500000,40000,el=>{
                if(!el.matches(selectors))return;
                if(++visits>4096||inside.length===96){clipped=true;return;}
                const place=placement(el),x=info(el,place);
                if(!x)return;
                const r=el.getBoundingClientRect();
                const group=r.bottom>0&&r.top<innerHeight&&r.right>0&&r.left<innerWidth?inside:outside;
                if(group.length<96)group.push({el,x,path:place.path});else clipped=true;
            });
            // Keep ordinary controls reachable even when a dropdown has many choices.
            function add(record,action,role,name,value,index){
                const key=String(state.length);
                state.push({record,action,index});
                const row={key,action,role,name:clip(name,120),value:clip(value,200)};
                if(record.outside)row.requires_scroll=true;
                controls.push(row);
            }
            function collect(group){
                const groups=[];
                for(const {el,x,path} of group){
                    if(state.length>=96||expired()){clipped=true;break;}
                    const record={el,path,signature:JSON.stringify(x),rawValue:el.value,url:location.href,
                        form:el.form,outside:group===outside};
                    // An off-screen hint is never actionable. Do not disclose
                    // field values, inferred input labels, or dropdown entries
                    // before scrolling and a fresh hit test.
                    if(record.outside){
                        if(x.role!=='select'||!el.multiple)
                            add(record,x.action,x.role,el.tagName==='INPUT'&&x.name===el.value?x.role:x.name,'');
                        continue;
                    }
                    if(x.role!=='select'){
                        add(record,x.action,x.role,x.name,x.value);
                        continue;
                    }
                    if(el.options.length>Math.min(512,budget)){clipped=true;continue;}
                    budget-=el.options.length;
                    record.list=choices(el);
                    const available=[];
                    for(const [i,o] of record.list.entries())if(o.active)available.push(i);
                    if(!available.length)continue;
                    if(!el.multiple){
                        // The parent retains its existing pipe-separated value summary.
                        const summary=available.slice(0,12).map(i=>record.list[i].value).join(' | ');
                        add(record,x.action,x.role,x.name,summary);
                    }
                    groups.push({record,name:x.name,available});
                }
                // Add individual choices after ordinary visible controls.
                // Interleave dropdowns so one large list cannot consume every slot.
                for(let n=0;groups.some(g=>n<g.available.length);n++){
                    for(const {record,name,available} of groups){
                        if(n>=available.length)continue;
                        if(state.length>=96||expired()){clipped=true;return;}
                        const i=available[n],o=record.list[i],multi=record.el.multiple;
                        const title=(o.group?o.group+' / ':'')+(o.label||o.value||('第 '+(i+1)+' 项'));
                        add(record,'invoke',multi?'checkbox':'option',clip(name,50)+(multi?'（多选）':'')+' · '+title,String(o.selected),i);
                    }
                }
            }
            collect(inside);
            collect(outside);
            globalThis.__lightSpaceControls={state,scanId};
            const text=body.text;
            const start=Number(offset);
            if(start>text.length||start&&/[\uDC00-\uDFFF]/.test(text[start]||''))return JSON.stringify({error:true});
            const part=text.slice(start,start+12000).replace(/[\uD800-\uDBFF]$/,'');
            const next=start+part.length;
            return JSON.stringify({title:clip(document.title,160),controls,text:part,
                nextOffset:next<text.length?next:null,truncated:body.truncated||clipped});
        }";

        private const string Apply = @"async function(key,action,value,origins,scanId) {" + CommonJs + @"
            const snapshot=globalThis.__lightSpaceControls;
            globalThis.__lightSpaceControls=null;
            if(!snapshot||snapshot.scanId!==scanId)return 'stale';
            const item=snapshot.state[key];
            if(!item||item.action!==action)return 'stale';
            const {record,index}=item, {el,list}=record, x=info(el);
            const current=()=>{
                const place=placement(el);
                return !expired()&&place&&record.path.length===place.path.length&&
                    record.path.every((n,i)=>n===place.path[i])&&record.url===location.href&&
                    record.form===el.form&&!el.matches(':disabled')&&
                    !record.outside&&(!el.matches('input,textarea,select')||!sensitive(el))&&visible(el,place,false);
            };
            if(!x||!current()||record.signature!==JSON.stringify(x)||record.rawValue!==el.value||
                list&&!sameOptions(list,el))return 'stale';
            // Do not issue an action twice. Allow a short read-only check for ARIA states
            // updated by the page's event loop. A cancelled click is not a successful edit.
            async function verify(test){
                for(let i=0;i<=5;i++){
                    if(!current())break;
                    if(test())return 'ok';
                    if(i<5)await new Promise(resolve=>setTimeout(resolve,30));
                }
                return 'unknown';
            }
            if(list){
                let n=index;
                if(action==='set_text'){
                    if(el.multiple)return 'scope';
                    const found=list.filter(o=>o.active&&(o.value===value||o.label===value));
                    if(found.length!==1)return 'scope';
                    n=list.indexOf(found[0]);
                }
                if(!list[n]?.active)return 'scope';
                if(!el.multiple&&list[n].selected)return 'ok';
                const selected=list.map((o,i)=>el.multiple?(n===i?!o.selected:o.selected):n===i);
                if(el.multiple)list[n].node.selected=selected[n];
                else el.selectedIndex=n;
                if(!sameOptions(list,el,selected))return 'unknown';
                el.dispatchEvent(new Event('input',{bubbles:true,composed:true}));
                if(!current())return 'unknown';
                el.dispatchEvent(new Event('change',{bubbles:true}));
                return verify(()=>sameOptions(list,el,selected));
            }
            if(action==='invoke'){
                if(el.tagName==='A'&&!permit(el.href))return 'scope';
                const check=x.attr||x.role==='checkbox'||x.role==='radio';
                const single=x.role==='radio'||x.role==='tab'||
                    x.role==='option'&&!record.path.some(n=>n.matches('[aria-multiselectable=true i]'));
                if(check&&single&&x.value==='true')return 'ok';
                el.click();
                if(!check)return 'ok';
                return verify(()=>{
                    const after=info(el);
                    return after&&after.role===x.role&&after.value!=='mixed'&&
                        (single?after.value==='true':after.value!==x.value);
                });
            }
            if(action!=='set_text'||el.maxLength>=0&&value.length>el.maxLength)return 'scope';
            if(el.tagName==='INPUT'&&/[\r\n]/.test(value))return 'scope';
            const proto=el.tagName==='TEXTAREA'?HTMLTextAreaElement.prototype:HTMLInputElement.prototype;
            const expected=value.replace(/\r\n?/g,'\n');
            Object.getOwnPropertyDescriptor(proto,'value').set.call(el,value);
            if(el.value!==expected)return 'unknown';
            el.dispatchEvent(new Event('input',{bubbles:true,composed:true}));
            if(!current())return 'unknown';
            el.dispatchEvent(new Event('change',{bubbles:true}));
            return verify(()=>el.value===expected&&!sensitive(el));
        }";

        private const string PrepareScroll = @"function(id) {
            globalThis.__lightSpaceScroll={id,doc:document,url:location.href};
            return 'ready';
        }";

        private const string ScrollFn = @"function(percent,id) {
            const pending=globalThis.__lightSpaceScroll;
            globalThis.__lightSpaceScroll=null;
            if(!pending||pending.id!==id||pending.doc!==document||pending.url!==location.href)return 'stale';
            const h=Math.max(0,document.documentElement.scrollHeight-innerHeight);
            window.scrollTo({top:h*Number(percent)/100,behavior:'instant'});
            return String(h?Math.max(0,Math.min(100,Math.round(window.scrollY*100/h))):0);
        }";

        private const string Demo = @"<!doctype html><html lang='zh-CN'><meta charset='utf-8'>
<title>轻境 · 城市书架</title><style>
*{box-sizing:border-box}body{margin:0;background:#f7f7f4;color:#153735;font:18px 'Microsoft YaHei',sans-serif}
main{width:976px;margin:44px auto}header,.row,.tag,section{display:flex;align-items:center}
header{justify-content:space-between;font-weight:600;letter-spacing:1px}header b{padding:8px 15px;background:#dceee5;border-radius:20px;color:#14684c;font-size:15px}
.brand{display:inline-block;background:#147963;color:white;font:700 22px Georgia;padding:8px 13px;border-radius:11px;margin-right:14px}
h1{font-size:48px;letter-spacing:-1px;margin:40px 0 8px}p{color:#546960;margin:0;line-height:1.8}
.row{gap:14px;margin:26px 0 32px}button,input{font:inherit;border-radius:11px;padding:16px 23px;border:1px solid #d0dcd6}
button{background:#086750;color:white;cursor:pointer;font-weight:600}input{flex:1;color:#152c26}button:last-child{background:white;color:#17684c}
section{gap:20px;align-items:stretch}article{background:white;flex:1;max-width:100%;border:1px solid #dfe5df;border-radius:15px;padding:18px}
.cover{height:118px;display:flex;align-items:end;padding:16px 20px;letter-spacing:4px;font-size:36px;font-family:SimSun,serif;color:white;font-weight:bold;border-radius:8px;background:linear-gradient(146deg,#407d72 60%,#24544d 60%)}
article:nth-child(2) .cover{background:linear-gradient(135deg,#bf7844 58%,#995836 58%)}
article:nth-child(3) .cover{background:linear-gradient(148deg,#5b799b 65%,#39516e 65%)}
h2{font-size:22px;margin:18px 0 6px}article p{font-size:16px}#status{margin:0 0 14px;color:#16604d;font-weight:bold}
footer{border-top:1px solid #d3dfd4;margin-top:34px;padding:12px 0;color:#637870;font-size:15px}
footer,footer div,footer label{display:flex;align-items:center;gap:18px}footer{justify-content:space-between}
footer [hidden]{display:none}footer button{font:inherit;border:1px solid #d0dcd6;background:white;color:#17684c;border-radius:8px;padding:8px 14px}
footer label{gap:7px}footer input{margin:0;accent-color:#086750;width:16px;height:16px}
</style><main><header><div><span class='brand'>L</span>轻境 &nbsp; / &nbsp; 浏览器工作台</div><b>离线示例 · JavaScript</b></header>
<h1>城市书架</h1><p>试着让助手填入「杭州」，再按「查找」。匹配结果会直接显示在这里。</p>
<div class='row'><input type='search' aria-label='城市或书名' placeholder='输入城市或书名'><button type='button' id='go'>查找</button>
<button type='button' id='clear'>显示全部</button></div><div id='status'></div>
<section><article><div class='cover'>杭州</div><h2>西湖边的手记</h2><p>沿湖走过一座小桥，听雨落在荷叶上。</p></article>
<article><div class='cover'>成都</div><h2>茶馆的午后</h2><p>竹椅与盖碗之间，藏着一段老街的故事。</p></article>
<article><div class='cover'>青岛</div><h2>灯塔下的风</h2><p>海风翻过红屋顶，吹向傍晚的码头。</p></article></section>
<footer><span id='notice'>仅使用虚构资料。网页控件在浏览器内部响应，试验不会提交到外部站点。</span>
<div id='prefs' hidden><label slot='mark'><input id='bookmark' type='checkbox'>保留书签</label></div><button type='button' id='settings' aria-expanded='false'>阅读偏好</button></footer></main>
<script>const input=document.querySelector('input');function find(){
const q=input.value.trim();let n=0;for(const b of document.querySelectorAll('article')){
b.hidden=!b.textContent.includes(q);if(!b.hidden)n++;}
document.getElementById('status').textContent=(q?'「'+q+'」的结果':'全部书目')+' · '+n+' 本';}
document.getElementById('go').onclick=find;document.getElementById('clear').onclick=()=>{input.value='';find()};find();
const prefs=document.getElementById('prefs'),panel=prefs.attachShadow({mode:'open'});
const byId=id=>panel.getElementById(id)||document.getElementById(id),settings=byId('settings');
const style=`<style>label{display:flex;align-items:center;gap:7px}input{margin:0;accent-color:#086750;width:16px;height:16px}
output{color:#16604d;font-weight:bold}button,select{font:inherit;border:1px solid #d0dcd6;background:white;color:#17684c;border-radius:8px;padding:8px 14px}
button[aria-pressed=true]{background:#dceee5}</style>`;
panel.innerHTML=style+`<label>时段<select id='time' aria-label='阅读时段'><option value='am'>晨读</option><option value='pm'>夜读</option></select></label>
<label><input type='radio' name='format' checked>纸本</label><label><input id='digital' type='radio' name='format'>电子版</label>
<slot name='mark'></slot><span id='actions'></span><output id='choice'></output>`;
const actions=byId('actions').attachShadow({mode:'open'});
actions.innerHTML=style+`<button type='button' id='pin' aria-pressed='false'>置顶</button>`;
const pin=actions.getElementById('pin');
settings.onclick=()=>{prefs.hidden=!prefs.hidden;byId('notice').hidden=!prefs.hidden;settings.setAttribute('aria-expanded',String(!prefs.hidden))};
function update(){
const pinned=pin.getAttribute('aria-pressed')==='true';
byId('choice').textContent=[byId('time').selectedOptions[0].text,byId('digital').checked?'电子版':'纸本',
byId('bookmark').checked?'保留书签':'不留书签',pinned?'已置顶':'未置顶'].join(' · ')}
panel.addEventListener('change',update);pin.onclick=()=>{pin.setAttribute('aria-pressed',String(pin.getAttribute('aria-pressed')!=='true'));update()};update();</script></html>";
    }
}
