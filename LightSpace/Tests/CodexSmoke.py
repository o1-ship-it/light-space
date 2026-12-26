"""Opt-in full-chain smoke test using an ephemeral local Codex profile.

Requires the existing account binding, a -CheckBuild test target, a packaged
0.4.0 release and codex.exe. No model inference or interactive desktop.
"""
import base64
import argparse
import hashlib
import json
import os
from pathlib import Path
import queue
import shutil
import subprocess
import tempfile
import threading
import time
import uuid


def check(value, reason):
    if not value:
        raise RuntimeError(reason)


def launch(args, cwd, env):
    proc = subprocess.Popen(args, cwd=cwd, env=env, stdin=subprocess.PIPE,
                            stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                            creationflags=subprocess.CREATE_NO_WINDOW)
    messages = queue.Queue()

    def read():
        for line in proc.stdout:
            messages.put(line)
        messages.put(None)

    threading.Thread(target=read, daemon=True).start()
    return proc, messages


def send(proc, line):
    proc.stdin.write(line.encode("utf-8") + b"\n")
    proc.stdin.flush()


def stop(proc):
    if proc is None:
        return
    try:
        proc.stdin.close()
    except BrokenPipeError:
        pass
    try:
        proc.wait(6)
    except subprocess.TimeoutExpired:
        proc.kill()
        proc.wait(5)
    proc.stdout.close()


def smoke(root, engine):
    repo = Path(__file__).resolve().parents[2]
    release = repo / "dist" / "LightSpace-0.4.0"
    tests = repo / "bin" / "LightSpace.tests"
    codex = shutil.which("codex.exe")
    check(codex, "Install Codex first")
    home, fixture = root / "home", root / "fixture"
    home.mkdir()
    fixture.mkdir()
    manifest = (release / "SHA256SUMS.txt").read_text(encoding="utf-8").splitlines()
    for component in ("Agent", "Station", "Mcp", "Desktop", "FileWorker", "Application"):
        name = "LightSpace." + component + ".exe"
        target = fixture / name
        shutil.copyfile(release / name, target)
        digest = hashlib.sha256(target.read_bytes()).hexdigest()
        check(digest + "  " + name in manifest, "Package integrity mismatch")
    manager = fixture / "轻境.exe"
    shutil.copyfile(tests / manager.name, manager)
    connector = json.dumps(str(fixture / "LightSpace.Mcp.exe"), ensure_ascii=False)
    (home / "config.toml").write_text(
        "[mcp_servers.light_space]\ncommand = " + connector + '\nargs = ["mcp"]\n', encoding="utf-8")
    env = {k: v for k, v in os.environ.items() if not k.startswith(("CODEX_", "OPENAI_"))}
    env["CODEX_HOME"] = str(home)
    harness = app = None
    try:
        harness, signals = launch([manager, "--live-codex", engine], fixture, env)

        def expect(name):
            value = signals.get(timeout=20)
            check(value and value.strip() == name.encode(), "Missing fixture acknowledgement: " + name)

        expect("ready")
        app, messages = launch([codex, "app-server"], home, env)
        serial = 0

        def rpc(method, params, notify=False):
            nonlocal serial
            request = dict(jsonrpc="2.0", method=method, params=params)
            serial += 1
            if not notify:
                request["id"] = serial
            send(app, json.dumps(request))
            if notify:
                return
            deadline = time.monotonic() + 20
            while time.monotonic() < deadline:
                line = messages.get(timeout=20)
                check(line, "Codex server stopped")
                reply = json.loads(line)
                if reply.get("id") == serial and "method" not in reply:
                    check("error" not in reply, "Codex rejected " + method)
                    return reply["result"]
            raise TimeoutError(method)

        rpc("initialize", dict(clientInfo=dict(name="lightspace_test", version="0.4.0"),
                               capabilities=dict(experimentalApi=True)))
        rpc("initialized", {}, True)
        servers = rpc("mcpServerStatus/list", {})["data"]
        tools = next(s for s in servers if s["name"] == "light_space")["tools"]
        props = tools["request_access"]["inputSchema"]["properties"]
        check(len(tools) == 22 and "require_agent" in props, "Unexpected connector schema")
        thread = rpc("thread/start", dict(cwd=str(home), ephemeral=True, sandbox="read-only",
                                          approvalPolicy="never"))["thread"]["id"]

        def call(tool, arguments=None, denial=None):
            result = rpc("mcpServer/tool/call", dict(server="light_space", tool=tool,
                         threadId=thread, arguments=arguments or {}))
            parts = result["content"]
            if denial:
                check(result.get("isError") and len(parts) == 1 and parts[0]["text"].startswith(denial + " "),
                      "Expected " + denial + " for " + tool)
                return None
            check(not result.get("isError"), "Unexpected refusal: " + tool)
            value = json.loads(parts[0]["text"])
            if len(parts) > 1:
                check(parts[1]["type"] == "image" and parts[1]["mimeType"] == "image/png", "Expected PNG")
                value["png"] = base64.b64decode(parts[1]["data"], validate=True)
            return value

        check(call("get_workspace_status")["state"] == "disconnected", "Implicit connection")
        note = engine == "note"
        native = engine == "win32"
        agent = engine in ("note", "firefox")
        request = dict(mode="note" if note else "application" if native else "browser",
                       purpose="独立便笺接口验收" if note else "离线控件接口验收", require_agent=agent, duration_minutes=2,
                       one_frame=True, permissions=["read", "write" if note else "interact", "view"])
        ask = call("request_access", request)
        check(ask["state"] == "pending" and ask["requireAgent"] == agent and "workspace_id" not in ask, "Implicit grant")
        if note:
            call("read_note", dict(workspace_id="pending"), "awaiting_approval")
        else:
            call("inspect_controls", dict(workspace_id="pending", offset=0), "awaiting_approval")
        send(harness, "approve " + ask["code"])
        expect("approved")
        status = call("get_workspace_status")
        check(status["state"] == "connected" and status["executionIdentity"] == ("light_space_agent" if agent else "current_user") and
              0 < status["expiresIn"] <= 120 and set(status["permissions"]) == set(request["permissions"]), "Grant mismatch")
        task = dict(workspace_id=status["workspace_id"])
        if note:
            initial = call("read_note", task)
            check(initial["body"] == "已准备好", "Wrong original")
            edited = dict(title=initial["title"], body="你好，轻境！")
            call("update_note", dict(**task, **edited))
            check(call("read_note", task) == edited, "Readback mismatch")
        else:
            check(status["engine"] == engine and status["mode"] == request["mode"], "Backend changed")
            def inspect():
                return call("inspect_controls", dict(**task, offset=0))
            def control(page, name):
                return next(c["control_id"] for c in page["controls"] if c["name"] == name)
            target = control(inspect(), "便笺内容" if native else "城市或书名")
            label = "生成预览" if native else "查找"
            value = "你好，轻境！" if native else "杭州"
            edit = dict(**task, control_id=target, value=value)
            call("set_control_text", edit)
            call("set_control_text", edit, "inspect_required")
            call("invoke_control", dict(**task, control_id=control(inspect(), label)))
            result = inspect()
            check(("「你好，轻境！」" if native else "「杭州」的结果 · 1 本") in result["text"], "Control result mismatch")
            call("revoke_permission", dict(**task, permission="read"))
            call("invoke_control", dict(**task, control_id=control(result, label)), "not_granted")
        frame = call("capture_workspace", task)
        if note:
            check((frame["width"], frame["height"]) == (960, 600) and "画布" in frame["source"], "Wrong frame source")
        elif native:
            check("PrintWindow" in frame["quality"] and frame["width"] > 500, "Wrong native frame")
        else:
            check((frame["width"], frame["height"]) == (1152, 800) and frame["source"].lower() == engine, "Wrong browser frame")
        call("capture_workspace", task, "not_granted")
        call("revoke_permission", dict(**task, permission="all"))
        check(call("get_workspace_status")["state"] == "disconnected", "Grant not released")
        send(harness, "verify " + base64.b64encode(hashlib.sha256(frame["png"]).digest()).decode("ascii"))
        expect("finished")
        check(harness.wait(10) == 0, "Fixture shutdown failure")
        print("PASS installed Codex app-server + packaged MCP + private test manager", engine, status["executionIdentity"])
        print("PASS 22 tools, pending denial, 2-minute grant, identity, read/update/readback, matching PNG, one-frame denial and revoke")
    finally:
        stop(app)
        stop(harness)


def run(engine):
    parent = Path(tempfile.gettempdir()).resolve()
    name = "LightSpace-Codex-" + uuid.uuid4().hex
    target = parent / name
    target.mkdir()
    try:
        smoke(target, engine)
    finally:
        check(target.resolve() == parent / name, "Unexpected test root")
        for attempt in range(30):
            try:
                shutil.rmtree(target)
                break
            except PermissionError:
                if attempt == 29:
                    raise
                time.sleep(0.2)
        print("PASS removed only the generated Codex test profile and fixture")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    cases = ["note", "firefox", "chrome", "edge", "win32"]
    parser.add_argument("cases", nargs="*", help="Optional cases: note firefox chrome edge win32 all")
    selected = parser.parse_args().cases or ["note"]
    if selected == ["all"]:
        selected = cases
    check(set(selected).issubset(cases), "Unknown case")
    for case in selected:
        run(case)
