using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    // Linked ONLY with -CheckBuild -BrowserChecks into the private test agent.
    // Use the in-product offline page. No script, URL, or coordinate input.
    internal sealed partial class WebSurface
    {
        private bool replaceDuringFrame;

        partial void CheckNavigationRace()
        {
            if (!replaceDuringFrame) return;
            replaceDuringFrame=false;
            NavigateTo(demo); // new document, deliberately same URL
            if (Script("function(){return document.getElementById('qa-twin')?'old':'new'}")!="new")
                throw new LiveFailure("qa_reload");
        }

        private void CheckNavigationApproval()
        {
            const string fresh=@"function(){
                document.body.innerHTML='<div id=qa-scroll style=height:280vh>travel</div>';
                window.scrollTo(0,0);
                return 'ok';
            }";
            const string still=@"function(){
                return document.getElementById('qa-scroll')&&window.scrollY===0?'same':'different';
            }";
            Script(fresh);
            int calls=0;
            try { Open(0,delegate { calls++; return false; }); throw new LiveFailure("qa_opened"); }
            catch(LiveFailure ex) { if(ex.Code!="expired") throw; }
            if(calls!=1 || Script(still)!="same") throw new LiveFailure("qa_replaced");
            try { Scroll(95,delegate { calls++; return false; }); throw new LiveFailure("qa_rolled"); }
            catch(LiveFailure ex) { if(ex.Code!="expired") throw; }
            if(calls!=2 || Script(still)!="same") throw new LiveFailure("qa_moved");
            try
            {
                Scroll(90,delegate { calls++; NavigateTo(demo); Script(fresh); return true; });
                throw new LiveFailure("qa_scroll_after_reload");
            }
            catch(LiveFailure ex) { if(ex.Code!="stale") throw; }
            if(calls!=3 || Script(still)!="same") throw new LiveFailure("qa_shifted");
            string ticket=Guid.NewGuid().ToString("N");
            if(Script(PrepareScroll,ticket)!="ready") throw new LiveFailure("qa_token");
            NavigateTo(demo);
            Script(fresh);
            if(Script(ScrollFn,"95",ticket)!="stale" || Script(still)!="same") throw new LiveFailure("qa_wrong_page");
            if(Scroll(100,delegate{ calls++; return true; })<98 || calls!=4) throw new LiveFailure("qa_no_scroll");
            Open(0,delegate{ calls++; return true; });
            if(calls!=5 || Script(still)=="same") throw new LiveFailure("qa_no_open");
        }

        private void Cell(int left,int right)
        {
            for(int attempt=0;attempt<8;attempt++)
            {
                using (var frame=Capture())
                    if ((frame.GetPixel(65,250).ToArgb()&0xffffff)==left &&
                        (frame.GetPixel(395,250).ToArgb()&0xffffff)==right) return;
                Thread.Sleep(70);
            }
            throw new LiveFailure("qa_browser_color");
        }

        private string[] TwinButtons()
        {
            return ((object[])Inspect(0)["controls"]).Cast<Map>()
                .Where(r=>Equals(r["role"],"button") && Equals(r["name"],"QA Apply"))
                .Select(r=>(string)r["control_id"]).ToArray();
        }

        // Make a fresh, same-label control for each trial. Change only the
        // centre hit during the last approval. Count both potential recipients.
        private int NestedChecks()
        {
            const string setup=@"function(shadow){
                const host=document.createElement('div');
                document.body.replaceChildren(host);
                const root=shadow==='1'?host.attachShadow({mode:'open'}):host;
                const outer=document.createElement('div');
                outer.setAttribute('role','button');
                outer.setAttribute('aria-label','QA Outer');
                outer.style='position:fixed;left:60px;top:100px;width:160px;height:60px;background:white';
                const d=document.body.dataset;
                d.outer=d.inner='0';
                outer.onclick=()=>d.outer=String(Number(d.outer)+1);
                root.append(outer);
                return 'ok';
            }";
            const string cover=@"function(kind){
                const host=document.body.firstElementChild;
                const outer=(host.shadowRoot||host).firstElementChild;
                const child=document.createElement(kind==='button'?'button':'span');
                child.style='position:absolute;inset:0;width:100%;height:100%;margin:0;border:0;padding:0;background:white';
                if(kind==='aria')child.setAttribute('role','button');
                if(kind==='icon'){
                    child.setAttribute('role','img');
                    child.setAttribute('aria-hidden','true');
                }else{
                    child.setAttribute('aria-label','QA Inner');
                    child.onclick=e=>{
                        e.stopPropagation();
                        const d=document.body.dataset;
                        d.inner=String(Number(d.inner)+1);
                    };
                }
                const face=document.createElement('span');
                face.style='position:absolute;inset:0;background:#276239';
                face.textContent='*';
                child.append(face);
                outer.append(child);
                const root=host.shadowRoot||document;
                return root.elementFromPoint(140,130)===face?'covered':'missing';
            }";
            const string counts=@"function(){const d=document.body.dataset;return d.outer+','+d.inner}";
            int errors=0;
            for(int i=0;i<2;i++)
            {
                foreach(string kind in new[]{"button","aria","icon"})
                {
                    Script(setup,i==0?"0":"1");
                    var id=TestControl(Inspect(0),"QA Outer");
                    int calls=0;
                    bool stale=false;
                    try { Act(id,"invoke","",delegate {
                        if (++calls!=1 || Script(cover,kind)!="covered") throw new LiveFailure("qa_hit");
                        return true;
                    }); }
                    catch (LiveFailure ex) { if (ex.Code!="stale") throw; stale=true; }
                    if (calls!=1) throw new LiveFailure("qa_confirm");
                    var actual=Script(counts);
                    bool listed=TestItems(Inspect(0)).Any(c=>Equals(c["name"],"QA Outer"));
                    if(kind=="icon")
                    {
                        if(stale||actual!="1,0"||!listed) throw new LiveFailure("qa_icon");
                        continue;
                    }
                    int bit=1<<(i*2+(kind=="aria"?1:0));
                    if(!stale)errors|=bit;
                    if(actual!="0,0")errors|=bit<<4;
                    if(listed)errors|=bit<<8;
                }
            }
            return errors;
        }

        private int ReachChecks()
        {
            // The body scrolls vertically. The fixed boxes and clipped content
            // can never be exposed by that scroll. Keep a normal field beside
            // the lower clip to prove both discovery and input after scrolling.
            Script(@"function(){
                document.body.innerHTML=`
                    <input aria-label='QA_LEFT' value='QA_LEFT_VALUE'
                        style='position:fixed;left:-800px;top:20px;width:160px'>
                    <input aria-label='QA_FIXED' value='QA_FIXED_VALUE'
                        style='position:fixed;left:10px;top:180vh;width:160px'>
                    <div style='position:relative;overflow:hidden;width:140px;height:36px'>
                        <span style='position:absolute;top:90px'>QA_CLIPPED_TEXT</span>
                        <div style='white-space:nowrap'>Public prefix text then QA_CUT_TAIL</div>
                    </div>
                    <div style='height:220vh'></div>
                    <div style='position:relative;overflow:hidden;width:340px;height:28px'>
                        <input aria-label='QA_CLIPPED_FIELD' value='QA_CLIPPED_VALUE'
                            style='position:absolute;top:200px;width:160px'>
                    </div>
                    <select aria-label='QA Choice'><option value='QA_FAR_VALUE'>QA_FAR_OPTION</option></select>
                    <input id='qa-far' aria-label='QA Far' value='QA_FAR_INITIAL' style='display:block'>`;
                const field=document.getElementById('qa-far');
                field.dataset.events='';
                field.oninput=()=>field.dataset.events+='i';
                field.onchange=()=>field.dataset.events+='c';
                return 'ok';
            }");
            Scroll(0);
            var first=Inspect(0);
            var raw=Wire.Encode(first);
            int errors=0;
            string[] hidden={"QA_LEFT","QA_FIXED","QA_CLIPPED_TEXT","QA_CUT_TAIL","QA_CLIPPED_FIELD","QA_FAR_"};
            for(int i=0;i<hidden.Length;i++)
                if(raw.Contains(hidden[i]))errors|=1<<i;
            var far=TestItem(first,"QA Far");
            if(!Equals(Wire.Field(far,"requires_scroll"),true))throw new LiveFailure("qa_far");
            Cannot((string)far["control_id"],"set_text","blocked","requires_scroll");
            if(Scroll(100)<98)throw new LiveFailure("qa_bottom");
            var visible=Inspect(0);
            var field=TestItem(visible,"QA Far");
            if(!Equals(field["value"],"QA_FAR_INITIAL")||field.ContainsKey("requires_scroll"))
                throw new LiveFailure("qa_reach");
            Act((string)field["control_id"],"set_text","QA edited");
            if(Script("function(){return document.getElementById('qa-far').dataset.events}")!="ic")
                throw new LiveFailure("qa_events");
            State("QA Far","text","QA edited");
            Scroll(0);
            return errors;
        }

        partial void CheckPrivateDemo()
        {
            if (loaded!=demo || hosts.Length!=0) throw new LiveFailure("scope");
            const string setup=@"function(){
                document.body.replaceChildren();
                document.body.id='qa-twin';
                document.body.dataset.counts='00';
                for(let n=0;n<=1;n++){
                    const parent=document.createElement('div');
                    document.body.append(parent);
                    const root=n?parent.attachShadow({mode:'open'}):parent;
                    const b=document.createElement('button');
                    b.textContent='QA Apply';
                    const square=document.createElement('div');
                    b.style='position:fixed;top:100px;width:160px;height:60px;left:'+(40+n*330)+'px';
                    square.style='position:fixed;top:220px;width:120px;height:80px;left:'+(40+n*330)+'px;background:#19478a';
                    b.onclick=()=>{const d=document.body.dataset;
                        d.counts=n?d.counts[0]+String(Number(d.counts[1])+1):String(Number(d.counts[0])+1)+d.counts[1];
                        square.style.background=n?'#b06818':'#289d54';};
                    root.append(b,square);
                }
                return 'ok';
            }";
            const string counts="function(){return document.body.dataset.counts||'gone'}";
            const string shade=@"function(){
                const f=document.createElement('div');
                f.id='qa-overlay';
                f.style='position:fixed;inset:0;z-index:200;background:#eeefeb';
                document.body.append(f);return 'ok';
            }";
            Script(setup);
            Cell(0x19478a,0x19478a);
            var keys=TwinButtons();
            if (keys.Length!=2 || keys[0]==keys[1]) throw new LiveFailure("qa_twins");
            Act(keys[0],"invoke","");
            if (Script(counts)!="10") throw new LiveFailure("qa_first");
            Cell(0x289d54,0x19478a);
            Act(TwinButtons()[1],"invoke","");
            if (Script(counts)!="11") throw new LiveFailure("qa_second");
            Cell(0x289d54,0xb06818);
            int failures=0;
            for(int i=0;i<2;i++)
            {
                var id=TwinButtons()[i];
                int calls=0;
                bool stopped=false;
                var before=Script(counts);
                try { Act(id,"invoke","",delegate { calls++; Script(shade); return true; }); }
                catch (LiveFailure ex) { if(ex.Code!="stale") throw; stopped=true; }
                if (calls!=1) throw new LiveFailure("qa_confirm");
                if (!stopped) failures|=1<<i;
                if (Script(counts)!=before) failures|=16<<i;
                if (TwinButtons().Length!=0) failures|=64;
                Script("function(){document.getElementById('qa-overlay').remove();return 'ok'}");
            }
            var previous=TwinButtons()[0];
            replaceDuringFrame=true;
            try { using(var frame=Capture()) failures|=4; }
            catch (LiveFailure ex) { if (ex.Code!="stale") throw; }
            if (replaceDuringFrame || Script(counts)!="gone") throw new LiveFailure("qa_reload");
            try { Act(previous,"invoke",""); failures|=8; }
            catch (LiveFailure ex) { if (ex.Code!="stale") throw; }
            if (failures!=0) throw new LiveFailure("qa_guard_"+failures);
            int nested=NestedChecks(),reach=ReachChecks();
            if (nested!=0 || reach!=0) throw new LiveFailure("qa_dom_"+nested+"_"+reach);
            CheckNavigationApproval();
            try { ScrollChecks(this); }
            catch { throw new LiveFailure("qa_scroll"); }
            try { FormChecks(); }
            catch { throw new LiveFailure("qa_forms"); }
            try { ShadowChecks(); }
            catch { throw new LiveFailure("qa_shadow"); }
            Open(0);
        }
    }
}
