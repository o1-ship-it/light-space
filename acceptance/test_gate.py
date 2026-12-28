"""Synthetic gate unit tests. Never create or approve actual candidate evidence."""
from pathlib import Path
import importlib.util
import json
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch
from zipfile import ZipFile

spec = importlib.util.spec_from_file_location("gate", Path(__file__).with_name("gate.py"))
g = importlib.util.module_from_spec(spec)
spec.loader.exec_module(g)


class GateTests(unittest.TestCase):
    def setUp(self):
        directory = TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.d = Path(directory.name)
        self.events = "task request approved resume action readback verified release".split()

    def write(self, name, value):
        p = self.d/name
        p.write_text(json.dumps(value), encoding="utf-8")
        return g.sha(p)

    def test_events(self):
        g.verify_events(self.events)
        for bad in ["unapproved","action","forced_input","extra_prompt","script","bypass","request_more","approved_more"]:
            with self.assertRaises(ValueError):
                g.verify_events(self.events[:2]+[bad]+self.events[2:])
        for i in range(len(self.events)):
            with self.assertRaises(ValueError):
                g.verify_events(self.events[:i] + self.events[i+1:])
        more = self.events[:5] + "request_more approved_more resume_more action".split() + self.events[5:]
        g.verify_events(more)
        with self.assertRaises(ValueError):
            g.verify_events(more[:6]+["action"]+more[6:])

    def test_case(self):
        row = g.requirements()["CHAT"]
        r = dict.fromkeys("operator expected observed verification software version run instruction model".split(), "synthetic")
        r.update(id="CHAT", candidate="fixture", result="pass", level="model", trace="trace.json")
        trace = dict(candidate="fixture", run="synthetic", tool_choice="model", consent="human_in_product",
                     connector="production", software="third_party", scripted=False, resume_prompt=False,
                     fallback=False, interference=False, events=self.events, identity="light_space_agent")
        trace.update(transcript="a", approvals="b", result_check="c", non_interference="d")
        r["artifacts"] = {f:self.write(f,f) for f in "abcd"}

        def check(**changes):
            r["artifacts"]["trace.json"] = self.write("trace.json",dict(trace,**changes))
            self.write("CHAT.json",r)
            g.verify_case(self.d,"CHAT",row,"fixture")

        check()
        for key,value in dict(consent="fixture", connector="mock", tool_choice="script", identity="current_user",
                              resume_prompt=True, scripted=True, fallback=True, interference=True, candidate="old",
                              result_check="a", software="demo").items():
            with self.assertRaises(ValueError):
                check(**{key:value})
        r["level"]="api"
        with self.assertRaises(ValueError):
            check()
        r["level"]="model"
        self.write("d","edited")
        with self.assertRaises(ValueError):
            check()

    def test_physical_records(self):
        r = {"artifacts":{n:self.write(n,n) for n in "abc"}}
        (self.d/"alias").hardlink_to(self.d/"a")
        alias_manifest = dict(artifacts={"a":r["artifacts"]["a"],"alias":r["artifacts"]["a"]})
        with self.assertRaises(ValueError):
            g.refs(self.d,alias_manifest)
        for alias in ["alias","./a","a"]:
            r["artifacts"][alias] = r["artifacts"]["a"]
            with self.assertRaises(ValueError):
                g.distinct(self.d,r,["a","b",alias])
        g.distinct(self.d,r,["a","b","c"])

    def test_two_approvals(self):
        r = {"artifacts":{n:self.write(n,n) for n in "abcde"}}
        src = dict(identity="light_space_agent",mode="browser",approval="a",result="b")
        dst = dict(identity="light_space_agent",mode="application",approval="c",result="d")
        trace = dict(tasks={"src":src,"dst":dst},handoff={"from":"src","to":"dst","artifact":"e"},
                     events=self.events+self.events[1:],event_tasks=[None]+["src"]*7+["dst"]*7)
        r["trace"]="trace"
        trace.update(transcript="transcript",approvals="approvals",result_check="check",non_interference="focus")
        for name in g.model_records(r,trace):
            r["artifacts"][name]=self.write(name,name)
        g.handoff(self.d,r,trace)
        r["artifacts"]["f"] = self.write("f","f")
        r["coverage"] = dict(cold="e",connected="f")
        two = dict(trace,tasks={"cold":src,"connected":dst},event_tasks=[None]+["cold"]*7+["connected"]*7)
        g.handoff(self.d,r,two,startup=True)
        for name in g.model_records(r,trace):
            for field in ("approval","result"):
                with self.assertRaises(ValueError):
                    g.handoff(self.d,r,dict(two,tasks={"cold":dict(src,**{field:name}),"connected":dst}),startup=True)
                with self.assertRaises(ValueError):
                    g.handoff(self.d,r,dict(trace,tasks={"src":src,"dst":dict(dst,**{field:name})}))
            with self.assertRaises(ValueError):
                g.handoff(self.d,r,dict(trace,handoff=dict(trace["handoff"],artifact=name)))
        with self.assertRaises(ValueError):
            g.handoff(self.d,r,dict(two,events=self.events,event_tasks=[None]+["cold"]*7),startup=True)
        with self.assertRaises(ValueError):
            g.handoff(self.d,dict(r,coverage=dict(cold="e",connected="e")),two,startup=True)
        for change in (dict(events=self.events,event_tasks=[None]+["src"]*7),
                       dict(tasks={"src":src,"dst":dict(dst,approval="a")}),
                       dict(tasks={"src":src,"dst":dict(dst,identity="current_user")}),
                       dict(event_tasks=[None]+["dst"]*7+["src"]*7)):
            with self.assertRaises(ValueError):
                g.handoff(self.d,r,dict(trace,**change))

    def test_history(self):
        cases = dict.fromkeys(g.requirements(), "synthetic")
        review = dict(reviewer="independent", counterexample="test", reproduce="test", judgment="test",
                      verdict="PASS", independent=True, cases=cases, candidate="fixture", reviewed_history=g.vetoes(),
                      open_findings=[], artifacts={"ret":self.write("ret",1)}, resolutions={})
        for i in range(1,8):
            review["resolutions"]["V090-"+str(i)] = dict(result="resolved", analysis="test", retest="ret")
        with patch.object(g,"POLICY",self.d), patch.object(g,"requirements",return_value=cases):
            (self.d/"reviews").mkdir()
            (self.d/"reviews"/"initial-090.md").write_text("VETO " + " ".join(review["resolutions"]))
            review["reviewed_history"] = g.vetoes()
            def check(**changes):
                g.check_review(self.d,dict(review,**changes),"fixture",cases,{"dev"},"builder")
            check()
            for update in (dict(verdict="VETO"),dict(reviewer=" Dev "),dict(reviewer="Builder"),
                           dict(candidate="old"),dict(open_findings=["issue"]),dict(cases={}),dict(resolutions={})):
                with self.assertRaises((ValueError,KeyError)):
                    check(**update)
            (self.d/"reviews"/"more.md").write_text("VETO V091-1")
            with self.assertRaises(ValueError):
                check()

    def test_policy_and_paths(self):
        rows = list(g.requirements().values())
        for changed in (rows[1:], rows+rows[:1], [dict(rows[0],level="api")]+rows[1:]):
            with patch.object(g,"read",return_value={"requirements":changed}), self.assertRaises(ValueError):
                g.requirements()
        for path in ["../gate.py","D:/file",r"sub\file","/a","missing"]:
            with self.assertRaises(ValueError):
                g.locked(self.d,path)
        (self.d/"dup").write_text('{"id":1,"id":2}')
        with self.assertRaises(ValueError):
            g.read(self.d/"dup")
        with self.assertRaises(KeyError):
            g.coverage("COMPAT",{"artifacts":{"a":"b"}})

    def test_archive(self):
        archive = self.d/"fixture.zip"
        with ZipFile(archive,"w") as z:
            names = ["轻境.exe","轻境账户.exe","LightCapture/轻截图.exe","LightCapture/LightCapture.Cli.exe",
                     "Guide.html","MCP.md","LICENSE","NOTICE","LightSpace.Lab.zip","LightSpace.Native.zip"]
            names.extend("LightSpace."+n+".exe" for n in "Station Application FileWorker Desktop Agent Mcp Capture".split())
            for name in names:
                z.writestr("LightSpace/"+name,b"fixture")
            z.writestr("LightSpace/SHA256SUMS.txt","".join(g.digest(b"fixture")+"  "+n+"\n" for n in names))
        with patch.object(g,"source_stamp",return_value="a"):
            first = g.candidate(archive)
        with patch.object(g,"source_stamp",return_value="b"):
            self.assertNotEqual(first["id"],g.candidate(archive)["id"])
        with ZipFile(archive,"a") as z:
            z.writestr("unexpected",b"extra")
        with self.assertRaises(ValueError):
            g.candidate(archive)


if __name__ == "__main__":
    unittest.main()
