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
                    return v.protocol==='https:'&&!v.username&&!v.password&&!v.port&&allowed.includes(v.hostname);
                } catch { return false; }
            }
            const clip=(s,n)=>String(s||'').replace(/\s+/g,' ').trim().slice(0,n).replace(/[\uD800-\uDBFF]$/,'');
            function info(el) {
                if(!el||!el.isConnected||el.ownerDocument!==document||el.matches(':disabled')||
                    el.closest('[inert],[hidden],[aria-hidden=true],[aria-disabled=true]')||
                    el.getClientRects().length===0)return null;
                const css=getComputedStyle(el);
                if(css.visibility!=='visible'||Number(css.opacity)===0||css.pointerEvents==='none')return null;
                if(el.checkVisibility&&!el.checkVisibility({checkOpacity:true,checkVisibilityCSS:true}))return null;
                const tag=el.tagName, type=(el.type||'').toLowerCase();
                let action='invoke',role='button',value='',destination='';
                if(tag==='A'){
                    if(!permit(el.href)||el.hasAttribute('download')||el.target&&el.target!=='_self')return null;
                    role='link';destination=el.href;value=new URL(destination).hostname;
                } else if(tag==='TEXTAREA'||(tag==='INPUT'&&['text','search','url','email','tel','number'].includes(type))){
                    if(el.readOnly||/password|one-time-code|cc-|username/i.test(el.autocomplete||''))return null;
                    action='set_text';role=tag==='TEXTAREA'?'textarea':type;value=clip(el.value,200);
                } else if(tag==='SELECT'){
                    role='select';action='set_text';value=clip(el.value,200);
                } else if(tag==='INPUT'&&['checkbox','radio'].includes(type)){
                    role=type;value=String(el.checked);
                } else if(tag==='BUTTON'||tag==='INPUT'&&['button','submit'].includes(type)||el.getAttribute('role')==='button'){
                    if(tag==='INPUT'&&!['button','submit'].includes(type))return null;
                    if(type==='submit'&&el.form){
                        destination=el.formAction&&el.hasAttribute('formaction')?el.formAction:el.form.action;
                        if(!permit(destination)||el.form.querySelector('input[type=password],input[type=file]'))return null;
                        value=new URL(destination,document.baseURI).hostname;
                    }
                } else return null;
                const label=(el.labels&&el.labels.length?el.labels[0].innerText:'');
                const labelled=(el.getAttribute('aria-labelledby')||'').trim().split(/\s+/).slice(0,8)
                    .map(id=>document.getElementById(id)?.innerText||'').join(' ').trim();
                const name=clip(el.getAttribute('aria-label')||labelled||label||el.innerText||el.placeholder||el.title||
                    (role==='button'?el.value:'')||el.name||role,120);
                return {role,action,name,value,destination};
            }
        ";
        private const string Scan = @"function(origins,offset) {" + CommonJs + @"
            const controls=[], state=[], inside=[], outside=[];
            let clipped=false, visits=0;
            for(const el of document.querySelectorAll('input,button,textarea,select,a[href],[role=button]')){
                if(++visits>4096||inside.length===96){clipped=true;break;}
                const x=info(el);
                if(!x)continue;
                const r=el.getBoundingClientRect();
                if(r.width<=0||r.height<=0)continue;
                const group=r.bottom>0&&r.top<innerHeight&&r.right>0&&r.left<innerWidth?inside:outside;
                if(group.length<96)group.push({el,x});else clipped=true;
            }
            // Keep controls in the current viewport reachable on long pages.
            if(inside.length+outside.length>96)clipped=true;
            for(const {el,x} of inside.concat(outside).slice(0,96)){
                const key=String(state.length);
                state.push({el,signature:JSON.stringify(x),rawValue:el.value,url:location.href});
                const item={key,action:x.action,role:x.role,name:x.name,value:x.value};
                if(x.role==='select')item.value=clip(Array.prototype.slice.call(el.options,0,12)
                    .filter(o=>!o.matches(':disabled')).map(o=>o.value).join(' | '),200);
                controls.push(item);
            }
            globalThis.__lightSpaceControls=state;
            const raw=(document.body?.innerText||'').slice(0,500001);
            const text=raw.slice(0,500000).replace(/[\uD800-\uDBFF]$/,'');
            const start=Number(offset);
            if(start>text.length||start&&/[\uDC00-\uDFFF]/.test(text[start]||''))return JSON.stringify({error:true});
            const part=text.slice(start,start+12000).replace(/[\uD800-\uDBFF]$/,'');
            const next=start+part.length;
            return JSON.stringify({title:clip(document.title,160),controls,text:part,
                nextOffset:next<text.length?next:null,truncated:raw.length>text.length||clipped});
        }";

        private const string Apply = @"function(key,action,value,origins) {" + CommonJs + @"
            const record=globalThis.__lightSpaceControls?.[key];
            globalThis.__lightSpaceControls=[];
            if(!record)return 'stale';
            const el=record.el, x=info(el);
            if(!x||x.action!==action||record.signature!==JSON.stringify(x)||record.url!==location.href||
                record.rawValue!==el.value)return 'stale';
            if(action==='invoke'){
                if(el.tagName==='A'&&!permit(el.href))return 'scope';
                el.click();
                return 'ok';
            }
            if(action!=='set_text')return 'scope';
            if(x.role==='select'){
                const option=Array.prototype.find.call(el.options,o=>o.value===value);
                if(!option||option.matches(':disabled'))return 'scope';
            }
            if(el.maxLength>=0&&value.length>el.maxLength)return 'scope';
            if(el.tagName==='INPUT'&&/[\r\n]/.test(value))return 'scope';
            const proto=el.tagName==='TEXTAREA'?HTMLTextAreaElement.prototype:
                el.tagName==='SELECT'?HTMLSelectElement.prototype:HTMLInputElement.prototype;
            Object.getOwnPropertyDescriptor(proto,'value').set.call(el,value);
            if(el.value!==value.replace(/\r\n?/g,'\n'))return 'unknown';
            el.dispatchEvent(new Event('input',{bubbles:true}));
            el.dispatchEvent(new Event('change',{bubbles:true}));
            return 'ok';
        }";

        private const string ScrollFn = @"function(percent) {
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
footer{border-top:1px solid #d3dfd4;margin-top:34px;padding:18px 0;color:#637870;font-size:15px}
</style><main><header><div><span class='brand'>L</span>轻境 &nbsp; / &nbsp; 浏览器工作台</div><b>离线示例 · JavaScript</b></header>
<h1>城市书架</h1><p>试着让助手填入「杭州」，再按「查找」。匹配结果会直接显示在这里。</p>
<div class='row'><input type='search' aria-label='城市或书名' placeholder='输入城市或书名'><button type='button' id='go'>查找</button>
<button type='button' id='clear'>显示全部</button></div><div id='status'></div>
<section><article><div class='cover'>杭州</div><h2>西湖边的手记</h2><p>沿湖走过一座小桥，听雨落在荷叶上。</p></article>
<article><div class='cover'>成都</div><h2>茶馆的午后</h2><p>竹椅与盖碗之间，藏着一段老街的故事。</p></article>
<article><div class='cover'>青岛</div><h2>灯塔下的风</h2><p>海风翻过红屋顶，吹向傍晚的码头。</p></article></section>
<footer>仅使用虚构资料。网页控件在浏览器内部响应，试验不会提交到外部站点。</footer></main>
<script>const input=document.querySelector('input');function find(){
const q=input.value.trim();let n=0;for(const b of document.querySelectorAll('article')){
b.hidden=!b.textContent.includes(q);if(!b.hidden)n++;}
document.getElementById('status').textContent=(q?'「'+q+'」的结果':'全部书目')+' · '+n+' 本';}
document.getElementById('go').onclick=find;document.getElementById('clear').onclick=()=>{input.value='';find()};find();</script></html>";
    }
}
