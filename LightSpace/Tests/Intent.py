"""Short-lived black-box adapter for a model, with isolated simulated consent only."""
from pathlib import Path
import json
import os
import re
import shutil
import subprocess
import sys
import time
import uuid

ROOT = Path(__file__).resolve().parents[2]
BASE = ROOT/"bin"/"acceptance"/"intent"


def run():
    source = ROOT/"bin"/"LightSpace.intent"
    token = uuid.uuid4().hex
    folder = BASE/("LightSpace-Intent-"+token)
    fixture = folder/"fixture"
    fixture.mkdir(parents=True)
    env = {k:v for k,v in os.environ.items() if not k.startswith(("CODEX_", "OPENAI_"))}
    env["LIGHTSPACE_TEST_AKELPAD_ZIP"] = str(ROOT/"bin"/"acceptance"/"editor"/"akelpad-x64.zip")
    try:
        for file in ["轻境.exe"]+["LightSpace."+name+".exe" for name in
                                   ("Agent","Station","Mcp","Desktop","FileWorker","Application")]:
            shutil.copyfile(source/file, fixture/file)
        with (folder/"result.log").open("wb") as log:
            proc = subprocess.Popen([fixture/"轻境.exe","--intent-editor"],cwd=fixture,
                                    stdin=subprocess.DEVNULL,stdout=log,stderr=log,env=env,
                                    creationflags=subprocess.CREATE_NO_WINDOW)
            print(token, flush=True)
            status = proc.wait()
        print("Simulated approval experiment exit", status, flush=True)
        return status
    finally:
        if fixture.resolve() == folder/"fixture" and folder.resolve().parent == BASE.resolve():
            for i in range(20):
                try:
                    shutil.rmtree(fixture)
                    break
                except PermissionError:
                    if i==19:
                        raise
                    time.sleep(.2)


def invoke(token, method, argument="{}"):
    if not re.fullmatch("[a-f0-9]{32}", token):
        raise ValueError("Invalid isolated test ID")
    root = BASE/("LightSpace-Intent-"+token)/"fixture"
    if root.resolve().parent.parent != BASE.resolve():
        raise ValueError("Invalid location")

    def read(path):
        for _ in range(500):
            if path.is_file():
                return json.loads(path.read_text(encoding="utf-8-sig"))
            time.sleep(.1)
        raise TimeoutError("No response. Never retry an uncertain operation.")

    if method=="catalog":
        data = read(root/"catalog.json")
        rows = data["tools"]
        if argument=="{}":
            return dict(instructions=data["instructions"], tools=[t["name"] for t in rows])
        return [t for t in rows if t["name"] in argument.split(",")]
    args = json.loads(argument)
    idx = 1+len(list(root.glob("*.in.json")))
    if idx>1 and not (root/f"{idx-1}.out.json").exists():
        raise ValueError("Previous response missing")
    tmp = root/f"{idx}.tmp"
    with tmp.open("x",encoding="utf-8") as output:
        json.dump(dict(name=method,arguments=args),output,ensure_ascii=False)
    tmp.rename(root/f"{idx}.in.json")
    if method=="finish":
        return "finish requested"
    result = read(root/f"{idx}.out.json")
    if "content" not in result or result.get("isError"):
        return result
    return json.loads(result["content"][0]["text"])


if __name__=="__main__":
    if sys.argv[1:] == ["start"]:
        sys.exit(run())
    print(json.dumps(invoke(*sys.argv[1:]),ensure_ascii=False))
