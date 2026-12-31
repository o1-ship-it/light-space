"""Local evidence gate. It never grants authority, publishes, or approves a run."""
import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
import re
import sys
import zipfile

ROOT = Path(__file__).resolve().parents[1]
POLICY = ROOT / "acceptance"
DATA = ROOT / "bin" / "acceptance"
LEVELS = dict.fromkeys("CHAT CONTINUE EXTEND BROWSER EDITOR GRAPHICS SHARED FOCUS".split(), "model")
LEVELS.update(ISOLATION="safety", PARITY="comparison", COMPAT="regression")
BASELINES = {"agent-sh/agent-workspace-windows", "pithpusher/backdesk", "DRo-2357/isolcua-mcp"}
PIN = re.compile("[a-f0-9]{64}")


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def digest(content):
    return hashlib.sha256(content).hexdigest()


def sha(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def unique(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, "duplicate field " + key)
        result[key] = value
    return result


def read(path):
    obj = json.loads(path.read_text(encoding="utf-8-sig"), object_pairs_hook=unique)
    require(isinstance(obj, dict), "expected object in " + path.name)
    return obj


def locked(base, relative):
    require(isinstance(relative, str) and relative and not any(c in relative for c in ":\\"),
            "invalid relative path")
    ref = PurePosixPath(relative)
    require(not ref.is_absolute() and ".." not in ref.parts, "path escapes evidence folder")
    path = base.joinpath(*ref.parts)
    require(path.is_file() and path.resolve().is_relative_to(base.resolve()), "missing local file " + relative)
    return path


def words(obj, *fields):
    for key in fields:
        value = obj.get(key)
        require(isinstance(value, str) and value.strip().lower() not in
                {"", "unknown", "todo", "pending", "n/a", "待填", "无", "未验证"}, "missing " + key)


def requirements():
    rows = read(POLICY/"requirements.json")["requirements"]
    mapped = {x["id"]: x for x in rows}
    require(len(mapped) == len(rows) and set(LEVELS) <= set(mapped), "core IDs removed or repeated")
    for key, row in mapped.items():
        require(row["level"] == LEVELS.get(key, "model"), "weakened " + key)
        words(row, "title", "pass", "reject")
    return mapped


def source_stamp():
    files = []
    for directory in ("LightSpace", "LightCapture", "acceptance/render"):
        for path in (ROOT/directory).rglob("*"):
            if not path.is_file() or any(p in {"dist", "bin", "obj", "__pycache__"}
                                        for p in path.relative_to(ROOT).parts):
                continue
            if path.suffix.lower() in {".cs", ".cpp", ".java", ".h", ".hpp", ".py", ".ps1", ".manifest", ".html", ".js",
                                      ".md", ".png", ".csproj", ".json", ".resx", ".lock", ""}:
                files.append(path)
    files.extend([ROOT/"LICENSE", ROOT/"NOTICE"])
    for name in ("requirements.json", "CONTRACT.md", "gate.py", "Build.ps1", "test_gate.py"):
        files.append(POLICY/name)
    rows = [(p.relative_to(ROOT).as_posix(), sha(p)) for p in files]
    return digest(json.dumps(sorted(rows), ensure_ascii=False).encode())


def candidate(archive):
    require(archive.is_file() and archive.suffix == ".zip", "candidate ZIP missing")
    with zipfile.ZipFile(archive) as z:
        names = z.namelist()
        manifest = "LightSpace/SHA256SUMS.txt"
        require(len(names) == len({name.casefold() for name in names}) and manifest in names, "invalid package")
        rows = z.read(manifest).decode("utf-8-sig").splitlines()
        seen = set()
        for row in rows:
            h, name = row.split("  ", 1)
            require(PIN.fullmatch(h) and name not in seen and ".." not in name and
                    not name.startswith("/") and not set(name).intersection(":\\"), "invalid manifest")
            require(str(PurePosixPath(name))==name and name!="SHA256SUMS.txt", "ambiguous entry")
            seen.add(name)
            with z.open("LightSpace/" + name) as f:
                require(hashlib.file_digest(f, "sha256").hexdigest() == h, "changed package entry")
        require({"轻境.exe", "轻境账户.exe", "LightSpace.Mcp.exe", "LightSpace.Agent.exe",
                 "LightSpace.Station.exe", "LightSpace.Desktop.exe", "LightSpace.FileWorker.exe",
                 "LightSpace.Application.exe", "LightSpace.Capture.exe", "LightSpace.Lab.zip",
                 "LightSpace.Native.zip", "LightCapture/轻截图.exe", "LightCapture/LightCapture.Cli.exe",
                 "Guide.html", "MCP.md", "LICENSE", "NOTICE"} <= seen and len(names) == len(seen)+1, "missing components")
    package = sha(archive)
    source = source_stamp()
    return {"package": package, "source": source, "id": digest((package+source).encode())}


def refs(folder, record):
    files = record.get("artifacts")
    require(isinstance(files, dict) and files, "missing artifacts")
    distinct(folder, record, list(files))
    for name, h in files.items():
        path = locked(folder, name)
        require(path.stat().st_size > 0 and sha(path) == h, "artifact missing or changed")


def distinct(folder, record, names):
    identities = set()
    for name in names:
        require(name in record["artifacts"], "unlisted source record")
        file = locked(folder, name)
        stat = file.stat()
        require(stat.st_ino != 0, "file identity unavailable")
        identities.add((stat.st_dev, stat.st_ino))
    require(len(identities) == len(names), "distinct source records required")


def model_records(record, trace):
    return [record["trace"], trace["transcript"], trace["approvals"],
            trace["result_check"], trace["non_interference"]]


def handoff(folder, record, trace, startup=False):
    events, owners = trace["events"], trace["event_tasks"]
    tasks = trace["tasks"]
    require(isinstance(events,list) and isinstance(owners,list) and len(events)==len(owners)
            and len(events)>1 and events[0]=="task" and owners[0] is None, "missing task mapping")
    if startup:
        src,dst = "cold","connected"
        artifacts = [record["coverage"][src],record["coverage"][dst]]
    else:
        src,dst = trace["handoff"]["from"],trace["handoff"]["to"]
        require(tasks[src]["mode"]=="browser" and tasks[dst]["mode"] in {"application","lab","files"},
                "browser and output task required")
        artifacts = [trace["handoff"]["artifact"]]
    require(src != dst and set(owners[1:]) == set(tasks) == {src,dst}, "two distinct tasks required")
    for name,task in tasks.items():
        require(task["identity"]=="light_space_agent", "missing independent identity")
        stream = [event for event,owner in zip(events,owners) if owner==name]
        require(stream.count("approved")==1, "one initial approval per task required")
        verify_events(["task"]+stream)
        artifacts.extend([task["approval"],task["result"]])
    # Compare roles together, including literal reuse of a single manifest key.
    # A manifest's distinct keys alone cannot enforce independence of its uses.
    distinct(folder, record, model_records(record,trace)+artifacts)
    if startup:
        return
    pairs = list(zip(owners[1:],events[1:]))
    require(pairs.index((src,"readback")) < max(i for i,pair in enumerate(pairs) if pair==(dst,"action")),
            "output did not follow browser readback")


def sequence(events, needed):
    stream = iter(events)
    return all(any(e == name for e in stream) for name in needed)


def verify_events(events):
    require(isinstance(events, list) and events and all(isinstance(e, str) for e in events),
            "missing event sequence")
    # No hidden calls between requesting a grant and actually resuming it.
    state = "start"
    transitions = {
        "start": {"task":"ready"},
        "ready": {"request":"pending"},
        "pending": {"approved":"approved"},
        "approved": {"resume":"active"},
        "active": {"action":"acting"},
        "acting": {"action":"acting","request_more":"pending_more","readback":"observed"},
        "observed": {"action":"acting","readback":"observed","request_more":"pending_more","verified":"done"},
        "pending_more": {"approved_more":"approved_more"},
        "approved_more": {"resume_more":"active"},
        "done": {"release":"closed"},
        "closed": {"request":"pending"},
    }
    for event in events:
        state = transitions.get(state, {}).get(event)
        require(state, "out-of-order or invalid event " + event)
    require(state == "closed", "incomplete result chain")


def coverage(key, r):
    expected = {
        "CONTINUE":"cold connected",
        "EXTEND":"decline timeout revoke replay new_target",
        "BROWSER":"cross_page dynamic_filter handoff separate_grants",
        "EDITOR":"open_project save_dialog build_error repair rerun disk_reopen office pdf",
        "GRAPHICS":"qt electron canvas menu shortcut dialog occlusion reopen",
        "SHARED":"selected twin read_only denied approved readback revoke still_running",
        "FOCUS":"foreground physical_input clipboard pause takeover emergency_stop cleanup",
        "ISOLATION":"identity children desktop readonly readwrite denied open_handles cancel log_privacy",
        "COMPAT":"hotkey covered twins process title legacy_mcp browser app files lab dpi idle working rollback",
    }
    for aspect in expected.get(key, "").split():
        artifact = r["coverage"][aspect]
        require(artifact in r["artifacts"] and artifact != r.get("trace"), "missing supporting evidence " + aspect)


def verify_case(folder, key, row, stamp):
    path = locked(folder, key+".json")
    r = read(path)
    require(r["id"] == key and r["candidate"] == stamp and r["result"] == "pass", "not passed on this build")
    require(r["level"] == row["level"], "wrong evidence class")
    words(r, "operator", "expected", "observed", "verification", "software", "version", "run")
    refs(folder, r)
    coverage(key, r)
    if row["level"] == "model":
        words(r, "instruction", "model", "trace")
        require(r["trace"] in r["artifacts"], "trace not in manifest")
        trace = read(locked(folder, r["trace"]))
        require(trace["candidate"] == stamp and trace["run"] == r["run"], "trace from different run")
        require(trace["tool_choice"] == "model" and trace["consent"] == "human_in_product" and
                trace["connector"] == "production" and trace["software"] == "third_party" and
                trace["scripted"] is False and trace["resume_prompt"] is False and
                trace["fallback"] is False and trace["interference"] is False, "not authentic end-to-end evidence")
        events = trace["events"]
        if key in {"BROWSER","CONTINUE"}:
            handoff(folder,r,trace,startup=key=="CONTINUE")
        else:
            verify_events(events)
        for field in ("transcript", "approvals", "result_check", "non_interference"):
            require(trace[field] in r["artifacts"], "missing supporting evidence " + field)
        distinct(folder,r,model_records(r,trace))
        if key == "EXTEND":
            require(sequence(events, ["resume","action","request_more","approved_more","resume_more",
                    "action","readback","verified"]) and trace["same_task"] is True and
                    trace["extended_time"] is False and trace["denial_control"] is True, "missing scope change")
        if key in {"SHARED", "EXTEND"} and trace["identity"] == "current_user":
            require(trace["identity"] == "current_user" and trace["existing"] is True and
                    trace["untouched_twin"] is True and trace["still_running"] is True, "not the existing window")
        else:
            require(key != "SHARED" and trace["identity"] == "light_space_agent", "independent account not proved")
        if key == "GRAPHICS":
            require({"qt","electron"} <= set(trace["frameworks"]), "missing graphics coverage")
    if key == "PARITY":
        runs = r["comparisons"]
        require(BASELINES <= set(runs), "missing open-source comparison")
        distinct(folder,r,[runs[name]["trace"] for name in BASELINES])
        for name in BASELINES:
            item = runs[name]
            words(item,"version","task","outcome","resources","user_steps","trace","elapsed","input","output","limitations")
            require(item["same_task"] is True and item["observed"] is True and
                    item["trace"] in r["artifacts"], "source-only comparison")
    return sha(path), r["operator"]


def vetoes():
    return {p.name:sha(p) for p in sorted((POLICY/"reviews").glob("*.md"))}


def check_review(folder, review, stamp, accepted, operators, builder):
    words(review, "reviewer", "counterexample", "reproduce", "judgment")
    require(review["verdict"] == "PASS" and review["candidate"] == stamp, "independent veto or stale review")
    blocked = {name.strip().casefold() for name in (*operators,builder)}
    require(review["independent"] is True and review["reviewer"].strip().casefold() not in blocked, "self-review")
    require(review["cases"] == accepted and len(accepted)==len(requirements()), "unreviewed evidence")
    history = vetoes()
    require(history and "initial-090.md" in history and review["reviewed_history"] == history and
            review["open_findings"] == [], "unresolved or new veto")
    refs(folder,review)
    findings = set()
    for name in history:
        document = (POLICY/"reviews"/name).read_text(encoding="utf-8-sig")
        ids = set(re.findall(r"\bV[0-9]+-[0-9]+\b", document))
        require(ids or "VETO" not in document, "unindexed veto " + name)
        findings.update(ids)
    require({"V090-"+str(i) for i in range(1,8)} <= findings, "missing historical finding")
    for finding in findings:
        resolved = review["resolutions"][finding]
        words(resolved,"analysis","retest")
        require(resolved["result"] == "resolved" and resolved["retest"] in review["artifacts"],
                "unverified resolution " + finding)


def evaluate():
    rows = requirements()
    issues, accepted, operators = [], {}, set()
    require((DATA/"current.json").is_file(),"no internal build registered")
    meta = read(DATA/"current.json")
    words(meta,"archive","builder")
    archive = locked(ROOT, meta["archive"])
    require(archive.resolve().is_relative_to((DATA/"builds").resolve()), "unexpected candidate location")
    current = candidate(archive)
    require(current == meta["candidate"], "source or package changed since build")
    stamp = current["id"]
    folder = DATA/"evidence"/stamp
    print("candidate", stamp)
    for key,row in rows.items():
        try:
            h,operator = verify_case(folder,key,row,stamp)
            operators.add(operator.casefold())
            accepted[key] = h
        except (ValueError, OSError, KeyError, TypeError, AttributeError) as exc:
            issues.append(key+" "+row["title"]+" | "+str(exc))
    try:
        review = read(locked(folder,"independent.json"))
        check_review(folder, review, stamp, accepted, operators, meta["builder"])
    except (ValueError,OSError,KeyError,TypeError,AttributeError) as exc:
        issues.append("independent | "+str(exc))
    return issues


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("status","check","stamp","record"))
    parser.add_argument("--archive")
    parser.add_argument("--builder")
    parser.add_argument("--source")
    args = parser.parse_args()
    rows = requirements()
    if args.action == "stamp":
        print(source_stamp())
        return 0
    if args.action == "record":
        require(args.archive and args.builder and args.source, "archive, builder and initial source stamp required")
        archive = Path(args.archive).resolve()
        require(archive.is_relative_to((DATA/"builds").resolve()), "internal build folder only")
        meta = candidate(archive)
        require(meta["source"] == args.source,"source changed during build")
        directory = DATA/"evidence"/meta["id"]
        directory.mkdir(parents=True,exist_ok=True)
        record = dict(archive=archive.relative_to(ROOT).as_posix(),candidate=meta,builder=args.builder)
        file = DATA/"current.json"
        tmp = file.with_suffix(".tmp")
        tmp.write_text(json.dumps(record,indent=2),encoding="utf-8")
        tmp.replace(file)
        print("Internal candidate only", meta["id"])
        return 0
    try:
        issues = evaluate()
    except (ValueError,KeyError,TypeError,AttributeError,OSError,zipfile.BadZipFile) as exc:
        issues = [str(exc)]+[key+" "+row["title"] for key,row in rows.items()]
    if issues:
        print("BLOCKED")
        for reason in issues:
            print("-",reason)
        return 1 if args.action=="check" else 0
    print("INDEPENDENT REVIEW PASSED — eligible for user review, no publication")
    return 0


if __name__=="__main__":
    sys.exit(main())
