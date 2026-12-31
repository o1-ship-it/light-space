"""Opt-in full-chain smoke test using an ephemeral local Codex profile.

Requires the existing account binding, a -CheckBuild test target, a packaged
0.9.0 release and codex.exe. No model inference or interactive desktop.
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
        with proc.stdout:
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
    # The reader owns stdout. Closing it here can block on its read lock.


def smoke(root, engine, isolated=False, candidate=None):
    repo = Path(__file__).resolve().parents[2]
    base = repo / "bin" / "LightSpace.local"
    if candidate is not None:
        check(len(candidate)==32 and all(c in '0123456789abcdef' for c in candidate), "Invalid internal build ID")
        base = repo / "bin" / "acceptance" / "builds" / candidate
    release = base / "LightSpace-0.9.0"
    tests = repo / "bin" / ("LightSpace.smoke" if isolated else "LightSpace.tests")
    source = repo / "LightSpace"
    built = (tests / "轻境.exe").stat().st_mtime_ns
    check(all(path.stat().st_mtime_ns <= built for path in source.glob("*/*.cs")
              if path.parent.name not in {"Tests", "Tools", "Setup"} or path.name in {"CodexFixture.cs", "Version.cs"}),
          "Test manager is older than the app sources. Run Build.ps1 -CheckBuild for the selected output directory.")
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
    if engine == "lab":
        filename = "LightSpace.Lab.zip"
        target = fixture / filename
        shutil.copyfile(release / filename, target)
        check(hashlib.sha256(target.read_bytes()).hexdigest() + "  " + filename in manifest,
              "Lab kit digest mismatch")
    manager = fixture / "轻境.exe"
    shutil.copyfile(tests / manager.name, manager)
    connector = json.dumps(str(fixture / "LightSpace.Mcp.exe"), ensure_ascii=False)
    (home / "config.toml").write_text(
        "[features]\nplugins = false\napps = false\nremote_plugin = false\n"
        "[mcp_servers.light_space]\ncommand = " + connector + '\nargs = ["mcp"]\n', encoding="utf-8")
    env = {k: v for k, v in os.environ.items() if not k.startswith(("CODEX_", "OPENAI_"))}
    env["CODEX_HOME"] = str(home)
    # Keep the throwaway profile offline even if the host refreshes plugin catalogs.
    env["GIT_ALLOW_PROTOCOL"] = "file"
    env["GIT_TERMINAL_PROMPT"] = "0"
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

        rpc("initialize", dict(clientInfo=dict(name="lightspace_test", version="0.9.0"),
                               capabilities=dict(experimentalApi=True)))
        rpc("initialized", {}, True)
        servers = rpc("mcpServerStatus/list", {})["data"]
        tools = next(s for s in servers if s["name"] == "light_space")["tools"]
        props = tools["request_access"]["inputSchema"]["properties"]
        check(len(tools) == 35 and "press_app_control" in tools and "require_agent" in props and "prepare" in props, "Unexpected connector schema")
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
            if result.get("isError"):
                code = parts[0].get("text", "unknown").split(" ", 1)[0] if parts else "unknown"
                raise RuntimeError("Unexpected refusal: %s (%s)" % (tool, code[:40]))
            value = json.loads(parts[0]["text"])
            if len(parts) > 1:
                check(parts[1]["type"] == "image" and parts[1]["mimeType"] == "image/png", "Expected PNG")
                value["png"] = base64.b64decode(parts[1]["data"], validate=True)
            return value

        check(call("get_workspace_status")["state"] == "disconnected", "Implicit connection")
        if engine == "lab":
            lab = dict(mode="lab", purpose="实验室接口验收", require_agent=True, duration_minutes=2,
                       permissions=["read", "execute", "write"])
            ask = call("request_access", lab)
            check(ask["state"] == "pending" and ask["requireAgent"] and "workspace_id" not in ask, "Implicit lab grant")
            call("read_lab_input", dict(workspace_id="pending", offset=0), "awaiting_approval")
            send(harness, "approve " + ask["code"])
            expect("approved")
            status = call("get_workspace_status")
            check(status["executionIdentity"] == "light_space_agent" and status["mode"] == "lab" and
                  status["engine"] == "python" and set(status["permissions"]) == set(lab["permissions"]), "Wrong lab grant")
            task = dict(workspace_id=status["workspace_id"])
            check(call("read_lab_input", dict(**task, offset=0))["text"] == "模拟延迟 13 ms", "Input mismatch")
            response = call("submit_program", dict(**task, language="python",
                            code="print('实验结果', int(input()) * 7)", stdin="6\n"))
            run = dict(**task, run_id=response["run_id"])
            check(call("get_run_result", run)["state"] == "awaiting_review", "Missing review gate")
            send(harness, "review " + run["run_id"])
            expect("ran")
            result = call("get_run_result", run)
            check(result["exitCode"] == 0 and result["stdout"].strip() == "实验结果 42", "Wrong program result")
            report = call("create_report", dict(**task, format="pdf", title="模拟报告", text=result["stdout"]))
            check(report["state"] == "staged" and report["saved"] is False, "Unsafe export")
            call("capture_workspace", task, "not_granted")
            call("revoke_permission", dict(**task, permission="all"))
            check(call("get_workspace_status")["state"] == "disconnected", "Lab not released")
            send(harness, "verify lab")
            expect("finished")
            check(harness.wait(10) == 0, "Lab fixture shutdown failure")
            print("PASS installed Codex app-server, 35 tools, LightSpaceAgent, lab approval, Python 42, PDF preview and revoke")
            return

        if engine == "grant":
            check({"app_name", "workspace_id", "start_url", "execution_mode", "browser_engine", "network_scope"}.issubset(props)
                  and "wait_seconds" in tools["get_workspace_status"]["inputSchema"]["properties"], "Missing consent tools")
            scope = dict(mode="application", require_agent=True)
            pending = call("request_access", dict(**scope, app_name="便笺排版实验", prepare=True,
                           purpose="读取实验便笺", duration_minutes=3, permissions=["read"]))
            check(pending["needs_setup"] and "workspace_id" not in pending and
                  pending["state"] == "pending", "Early app launch or grant")
            wait = dict(mode="application", wait_seconds=10)
            send(harness, "launch " + pending["code"])
            status = call("get_workspace_status", wait)
            expect("started")
            check(status["executionIdentity"] == "light_space_agent" and status["permissions"] == ["read"] and
                  status["state"] == "connected" and status["expiresIn"] <= 180, "Early or wrong scope")
            task = dict(workspace_id=status["workspace_id"])
            def query():
                return call("inspect_controls", dict(**task, offset=0))
            def locate(label):
                return next(c["control_id"] for c in query()["controls"] if c["name"] == label)
            before = query()["text"]
            call("set_control_text", dict(**task, control_id="a"*32, value="不应提交"), "not_granted")
            change = dict(**scope, **task, purpose="填写便笺并生成预览", duration_minutes=4, permissions=["read", "interact"])
            ask = call("request_access", change)
            check(ask["change"] == "pending" and ask["previousPermissions"] == ["read"] and
                  ask["code"] != pending["code"] and "workspace_id" not in ask, "Scope change leaked")
            call("inspect_controls", dict(**task, offset=0), "awaiting_approval")
            send(harness, "change " + ask["code"])
            result = call("get_workspace_status", wait)
            expect("allowed")
            check(result["change"] == "approved" and result["workspace_id"] == task["workspace_id"] and
                  result["expiresIn"] <= status["expiresIn"] and result["executionIdentity"] == "light_space_agent"
                  and set(result["permissions"]) == {"read", "interact"} and query()["text"] == before,
                  "Changed workspace, extended time or lost state")
            call("capture_workspace", task, "not_granted")
            value = "一次授权后，原任务继续"
            call("set_control_text", dict(**task, control_id=locate("便笺内容"), value=value))
            call("invoke_control", dict(**task, control_id=locate("生成预览")))
            check("「" + value + "」" in query()["text"], "Result not verified")
            call("revoke_permission", dict(**task, permission="all"))
            send(harness, "verify grant")
            expect("finished")
            check(harness.wait(10)==0, "Grant shutdown")
            print("PASS grant: named app + one local consent, wait, reauthorize on same workspace, no extension, verified preview, revoke")
            return

        if engine == "background":
            scopes = ["read", "interact", "view", "pointer", "keyboard", "menu"]
            ask = call("request_access", dict(mode="application", purpose="后台窗口和按键联调",
                       prepare=True, require_agent=True, duration_minutes=3, one_frame=False, permissions=scopes))
            check(ask["needs_setup"] and "workspace_id" not in ask, "Setup barrier missing")
            send(harness, "select " + ask["code"])
            expect("selected")
            check(not call("list_workspaces")["workspaces"], "Selection granted rights")
            call("list_key_targets", dict(workspace_id="pending"), "awaiting_approval")
            send(harness, "approve " + ask["code"])
            expect("approved")
            state = call("get_workspace_status", dict(mode="application"))
            check(state["executionIdentity"] == "light_space_agent" and set(state["permissions"]) == set(scopes)
                  and not state["oneFrame"], "Unexpected identity or permissions")
            task = dict(workspace_id=state["workspace_id"])

            def read():
                return call("inspect_controls", dict(**task, offset=0))

            def picture():
                time.sleep(1.05)
                return call("capture_workspace", task)

            for kind, expected in (("right_click", "右键"), ("double_click", "双击"), ("wheel_down", "向下滚动")):
                shot = picture()
                event = dict(**task, gesture=kind, frame_id=shot["frame_id"], x=161, y=276, to_x=161, to_y=276)
                call("app_pointer", event)
                call("app_pointer", event, "frame_required")
                check(any(line.startswith(expected) for line in read()["text"].splitlines()), "Wrong gesture outcome")
            for name in ("打开详情 A", "打开详情 B"):
                row = next(c for c in read()["controls"] if c["name"] == name)
                call("invoke_control", dict(**task, control_id=row["control_id"]))
            for _ in range(15):
                if len(call("list_app_windows", task)["windows"]) == 3:
                    break
                time.sleep(0.2)
            time.sleep(1.05)
            overview = call("capture_app_overview", dict(**task, layout="tiles", offset=0))
            check(len(overview["windows"]) == 3 and all(r["captured"] for r in overview["regions"])
                  and "frame_id" not in overview and overview["png"].startswith(b"\x89PNG"), "Overview")
            target = next(w for w in overview["windows"] if not w["primary_process"])
            call("select_app_window", dict(**task, window_id=target["window_id"]))
            child = read()
            check("卡片 B" in child["text"], "Ambiguous child")
            layout = child.get("layout", {})
            regions = layout.get("regions", [])
            check(len(regions) == 3 and len(child["controls"]) == 3 and
                  sorted(r["index"] for r in regions) == [0, 1, 2] and
                  all(r["width"] > 0 and r["height"] > 0 and r["x"] >= 0 and r["y"] >= 0 and
                      r["x"] + r["width"] <= layout["width"] and
                      r["y"] + r["height"] <= layout["height"] for r in regions)
                  and "frame_id" not in child and "png" not in child, "Invalid card control diagram")
            for key, value in (("ctrl+a", ""), ("insert_text", "轻境联调")):
                entry = next(t for t in call("list_key_targets", task)["targets"] if t["role"] == "text")
                check(key in entry["keys"], "Key not offered on edit")
                op = dict(**task, target_id=entry["target_id"], key=key, value=value)
                check(call("app_key", op)["verified"], "Key effect unverified")
                call("app_key", op, "keys_required")
            command = next(m for m in call("list_app_commands", task)["commands"] if "确认名称" in m["label"])
            cmd = dict(**task, command_id=command["command_id"])
            reply = call("invoke_app_command", cmd)
            check(reply["queued"] and not reply["verified"], "Queue misrepresented as result")
            call("invoke_app_command", cmd, "commands_required")
            for _ in range(15):
                if "已确认 · 轻境联调" in read()["text"]:
                    break
                time.sleep(0.1)
            else:
                raise RuntimeError("No independent readback")
            call("revoke_permission", dict(**task, permission="interact"))
            for tool in ("list_app_commands", "list_key_targets"):
                call(tool, task, "not_granted")
            for primary, evidence in ((True, "未命名"), (False, "已确认 · 轻境联调")):
                windows = call("list_app_windows", task)["windows"]
                card = next(w for w in windows if w["primary_process"] == primary and "详情" in w["title"])
                call("select_app_window", dict(**task, window_id=card["window_id"]))
                contents = read()["text"]
                check(evidence in contents and ("卡片 A" if primary else "卡片 B") in contents,
                      "Cross-window readback did not match")
            frame = picture()
            check("frame_id" not in frame, "Orphan pointer grant")
            call("revoke_permission", dict(**task, permission="all"))
            send(harness, "verify " + base64.b64encode(hashlib.sha256(frame["png"]).digest()).decode("ascii"))
            expect("finished")
            check(harness.wait(10) == 0, "Background fixture shutdown failure")
            print("PASS background Codex: chat, real approved IPC, right/double/wheel, tiles, child, keys, menu, readback, other window unchanged, revoke")
            return

        if engine in ("combined", "chat"):
            def propose(mode, purpose):
                item = dict(mode=mode, purpose=purpose, require_agent=True,
                            permissions=["read", "interact"], duration_minutes=2)
                if engine == "chat":
                    item["prepare"] = True
                pending = call("request_access", item)
                if engine == "chat":
                    check(pending["needs_setup"] is True, "Missing setup prompt")
                check(pending["state"] == "pending" and pending["mode"] == mode and
                      "workspace_id" not in pending, "Unexpected grant")
                return pending["code"]

            def approve(mode, code):
                send(harness, "approve " + code)
                expect("approved")
                result = call("get_workspace_status", dict(mode=mode))
                check(result["executionIdentity"] == "light_space_agent" and result["mode"] == mode and
                      result["state"] == "connected" and set(result["permissions"]) == {"read", "interact"},
                      "Cross-task rights or identity")
                return dict(workspace_id=result["workspace_id"])

            def inspect(task):
                return call("inspect_controls", dict(**task, offset=0))

            def find(task, name):
                return next(c["control_id"] for c in inspect(task)["controls"] if c["name"] == name)

            if engine == "chat":
                second = propose("application", "填写查到的书名")
                first = propose("browser", "查找杭州书目")
            else:
                call("request_access", {}, "mode_required")
                first = propose("browser", "查找杭州书目")
                second = propose("application", "填写查到的书名")
            check(first != second and call("get_workspace_status")["state"] == "multiple", "Pair not separated")
            check(not call("list_workspaces")["workspaces"], "Pending tasks disclosed")
            if engine == "chat":
                send(harness, "select " + first + " " + second)
                expect("selected")
                check(not call("list_workspaces")["workspaces"], "Selection granted access")
            web = approve("browser", first)
            check(len(call("list_workspaces")["workspaces"]) == 1 and
                  call("get_workspace_status", {"mode": "application"})["state"] == "pending", "Implicit app grant")
            call("set_control_text", dict(**web, control_id=find(web, "城市或书名"), value="杭州"))
            call("invoke_control", dict(**web, control_id=find(web, "查找")))
            books = inspect(web)["text"]
            check("「杭州」的结果 · 1 本" in books and "西湖边的手记" in books and "茶馆的午后" not in books, "Book lookup")
            rows = [line.strip() for line in books.splitlines() if line.strip()]
            title = rows[rows.index("杭州") + 1]
            check(title == "西湖边的手记", "Wrong book title")
            app_task = approve("application", second)
            items = call("list_workspaces")["workspaces"]
            check(len(items) == 2 and {w["workspace_id"] for w in items} ==
                  {web["workspace_id"], app_task["workspace_id"]}, "Lost workspace")
            call("capture_workspace", web, "not_granted")
            call("capture_workspace", app_task, "not_granted")
            call("inspect_controls", dict(workspace_id="missing", offset=0), "expired_id")
            call("revoke_permission", dict(**web, permission="all"))
            check(call("get_workspace_status", {"mode": "browser"})["state"] == "disconnected", "Browser still linked")
            call("inspect_controls", dict(**web, offset=0), "expired_id")
            call("set_control_text", dict(**app_task, control_id=find(app_task, "便笺内容"), value=title))
            call("invoke_control", dict(**app_task, control_id=find(app_task, "生成预览")))
            check(("「" + title + "」") in inspect(app_task)["text"], "Preview mismatch")
            call("revoke_permission", dict(**app_task, permission="all"))
            check(call("get_workspace_status")["state"] == "disconnected", "Remaining approval")
            send(harness, "verify combined")
            expect("finished")
            check(harness.wait(10) == 0, "Combined fixture shutdown failure")
            print(f"PASS {engine} Codex: separate approvals, Firefox lookup, browser revoke, app preview, no image grants, cleanup")
            return

        note = engine == "note"
        drawing = engine == "drawing"
        characters = engine == "characters"
        native = engine in ("win32", "drawing", "characters")
        agent = engine in ("note", "firefox", "drawing", "characters")
        request = dict(mode="note" if note else "application" if native else "browser",
                       purpose="独立便笺接口验收" if note else "离线控件接口验收", require_agent=agent, duration_minutes=2,
                       one_frame=True, permissions=["read", "write" if note else "interact", "view"])
        if drawing:
            request.update(purpose="独立画布接口验收", one_frame=False)
            request["permissions"].append("pointer")
        if characters:
            request.pop("one_frame")
            request.update(purpose="字符映射表控件验收", permissions=["read", "interact"])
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
        if characters:
            check(status["mode"] == "application" and status["engine"] == "win32", "Windows backend changed")
            call("capture_workspace", task, "not_granted")
            windows = call("list_app_windows", task)["windows"]
            check(sum(w["selected"] and w["primary_process"] for w in windows) == 1, "Wrong application window")
            page = call("inspect_controls", dict(**task, offset=0))
            fields = [c for c in page["controls"] if c["action"] == "set_text"]
            check(len(fields) == 1 and "文档" not in fields[0]["value"], "Ambiguous Character Map input")
            edit = dict(**task, control_id=fields[0]["control_id"], value="文档")
            call("set_control_text", edit)
            call("set_control_text", edit, "inspect_required")
            page = call("inspect_controls", dict(**task, offset=0))
            fields = [c for c in page["controls"] if c["action"] == "set_text"]
            check(len(fields) == 1 and fields[0]["value"] == "文档" and "文档" in page["text"], "Wrong edit result")
            call("capture_workspace", task, "not_granted")
            call("revoke_permission", dict(**task, permission="read"))
            edit.update(control_id=fields[0]["control_id"], value="已撤销")
            call("set_control_text", edit, "not_granted")
            call("revoke_permission", dict(**task, permission="all"))
            check(call("get_workspace_status")["state"] == "disconnected", "Grant not released")
            send(harness, "verify characters")
            expect("finished")
            check(harness.wait(10) == 0, "Character Map fixture shutdown failure")
            print("PASS Codex + packaged MCP, independent Windows Character Map, read/interact only, no frames, edit/readback, stale ID and revoke")
            return
        if drawing:
            check(status["mode"] == "application" and status["engine"] == "win32" and
                  not status["oneFrame"], "Drawing backend changed")
            windows = call("list_app_windows", task)["windows"]
            check(len(windows) == 1 and windows[0]["selected"] and windows[0]["primary_process"],
                  "Unexpected window inventory")
            selection = dict(**task, window_id=windows[0]["window_id"])
            check(call("select_app_window", selection)["selected"], "Window not selected")
            call("select_app_window", selection, "list_required")
            before = call("capture_workspace", task)
            check(before["width"] == 844 and before["validForSeconds"] == 60, "Unexpected action frame")
            drag = dict(**task, frame_id=before["frame_id"], gesture="drag", x=161, y=276, to_x=268, to_y=306)
            check(call("app_pointer", drag)["delivered"], "Gesture not delivered")
            call("app_pointer", drag, "frame_required")
            result = call("inspect_controls", dict(**task, offset=0))
            check("240, 200" in result["text"], "Wrong destination")
            time.sleep(1.05)
            frame = call("capture_workspace", task)
            check(frame["png"] != before["png"] and frame["frame_id"] != before["frame_id"], "Old image")
            call("revoke_permission", dict(**task, permission="pointer"))
            call("app_pointer", dict(drag, frame_id=frame["frame_id"]), "not_granted")
            call("revoke_permission", dict(**task, permission="all"))
            check(call("get_workspace_status")["state"] == "disconnected", "Grant not released")
            send(harness, "verify " + base64.b64encode(hashlib.sha256(frame["png"]).digest()).decode("ascii"))
            expect("finished")
            check(harness.wait(10) == 0, "Fixture shutdown failure")
            print("PASS Codex + packaged MCP, independent app, window selection, drag A to 240,200, verified PNG, replay and revoke")
            return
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
        print("PASS 35 tools, pending denial, 2-minute grant, identity, read/update/readback, matching PNG, one-frame denial and revoke")
    finally:
        stop(app)
        stop(harness)


def run(engine, isolated=False, candidate=None):
    parent = Path(tempfile.gettempdir()).resolve()
    name = "LightSpace-Codex-" + uuid.uuid4().hex
    target = parent / name
    target.mkdir()
    try:
        smoke(target, engine, isolated, candidate)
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
    cases = ["note", "firefox", "chrome", "edge", "win32", "drawing", "characters", "combined", "chat", "background", "grant", "lab"]
    parser.add_argument("cases", nargs="*", help="Optional cases: note firefox chrome edge win32 drawing characters combined chat background grant lab all")
    parser.add_argument("--isolated", action="store_true", help="Use a fresh -CheckBuild build from bin/LightSpace.smoke")
    parser.add_argument("--candidate", help="Internal build ID under bin/acceptance/builds")
    options = parser.parse_args()
    selected = options.cases or ["note"]
    if selected == ["all"]:
        selected = cases
    check(set(selected).issubset(cases), "Unknown case")
    for case in selected:
        run(case, options.isolated, options.candidate)
