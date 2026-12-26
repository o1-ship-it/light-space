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

        internal static void CheckControls(string engine)
        {
            using (var probe = new WebSurface(engine, null, new string[0], null))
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
                string first = TestControl(top, "公开输入");
                // The initial 200 characters returned to the client do not change.
                probe.Script("function(){document.querySelector('#first').value+='变动';return 'ok';}");
                probe.MustRefuse(first, "stale");
                probe.MustRefuse(TestControl(probe.Inspect(0), "城市"), "scope");
                var cloned = TestControl(probe.Inspect(0), "公开输入");
                probe.Script("function(){const x=document.querySelector('#first');x.replaceWith(x.cloneNode());return 'ok';}");
                probe.MustRefuse(cloned, "stale");
                if (probe.Scroll(100) < 98) throw new InvalidOperationException("No scrolling");
                probe.Act(TestControl(probe.Inspect(0), "第179行"), "invoke", "");
                TestControl(probe.Inspect(0), "已确认");
                Console.WriteLine("PASS {0}: scroll past 96 controls, invisible/secret inputs excluded, replaced nodes, stale values, disabled options", engine);
            }
        }
    }
}
