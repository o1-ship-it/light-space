"""Opt-in Windows diagnostic. No production build targets or general launcher."""
from pathlib import Path
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
CONSENT = "--authorized-synthetic-pair"


def stage(target, graphics=False, app_window=False):
    """Patch only this disposable build. Refuse any missing or ambiguous anchor."""
    src = ROOT / "LightSpace"
    local = target / "LightSpace"
    for path in src.rglob("*"):
        if path.is_file() and path.suffix.lower() in {".cs", ".ps1", ".manifest"}:
            if path.is_symlink() or not path.resolve().is_relative_to(src):
                raise ValueError("Unexpected project link")
            out = local / path.relative_to(src)
            out.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(path, out)

    def update(name, *edits):
        path = local / name
        text = path.read_text(encoding="utf-8-sig")
        for before, after in edits:
            if text.count(before) != 1:
                raise RuntimeError(f"Review updated source in {name}: {before!r}")
            text = text.replace(before, after)
        path.write_text(text, encoding="utf-8-sig")

    def section(name, start, end, replacement):
        text = (local / name).read_text(encoding="utf-8-sig")
        loc = text.index(start)
        update(name, (text[loc:text.index(end, loc) if end else None], replacement))

    # Keep the manager-side enrollment, identity, restricted pipe and work-tree
    # checks. Neither binary accepts a user-selected executable, HWND or path.
    update("Runtime/AgentChannel.cs",
           ("sealed class AgentChannel", "sealed partial class AgentChannel"))
    update("Runtime/AgentProcess.cs",
           ("sealed class AgentProcess", "sealed partial class AgentProcess"))
    section("Runtime/AgentProcess.cs", "                job = CreateJobObject(",
            "                var startup = ", "                RestrictFixture();\n")
    update("Live/ApplicationChannel.cs", ("private static IntPtr NewDesktop(", "internal static IntPtr NewDesktop("))
    update("Runtime/AgentProgram.cs", ("AgentService.Run(client, args[3]);", "RenderProbe.Worker(client, args[3]);"))
    # Compile only the existing private station, the fixed worker, its two
    # required companion files and a CLI harness. No MCP or manager entry point.
    section("Build.ps1", "Build-LightSpaceTarget 'LightSpace.Application.exe'", None,
            """Build-LightSpaceTarget 'LightSpace.FileWorker.exe' 'LightSpace.FileWorker' $files @('/define:FILE_WORKER')
Build-LightSpaceTarget 'LightSpace.Desktop.exe' 'LightSpace.DesktopWorker' $desktop @('/target:winexe')
Build-LightSpaceTarget 'MarkerPair.exe' 'LightSpace.RenderProbe' $common @('/nowarn:0649')
""")
    if graphics:
        # Window-only interop from LightCapture. Never construct a display item,
        # request borderless access or start a picker. Cursor capture stays off.
        capture = (ROOT / "LightCapture/GraphicsWindow.cs").read_text(encoding="utf-8-sig")
        if "session.IsCursorCaptureEnabled = false;" not in capture or "CreateForMonitor" in capture:
            raise RuntimeError("Review capture scope")
        narrow = "size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > 32 * 1024 * 1024"
        if capture.count(narrow) != 1:
            raise RuntimeError("Review size guard")
        capture = capture.replace(narrow, "size.Width != 480 || size.Height != 300")
        # Phase tags identify the failing API without logging a title, a
        # service list or any physical desktop content.
        entry = "        internal static Bitmap Take(IntPtr target, Action authorize)"
        if capture.count(entry) != 1:
            raise RuntimeError("Review WGC entry point")
        capture = capture.replace(entry, "        internal static string Phase;\n" + entry)
        for phase, line in [("support", "if (!GraphicsCaptureSession.IsSupported())"),
                            ("factory", "var factory = (IItemFactory)"),
                            ("item", "IntPtr raw = factory.CreateForWindow"),
                            ("size", "var size = item.Size;"),
                            ("device-pool-session", "using (var device = NewDevice())"),
                            ("cursor", "session.IsCursorCaptureEnabled = false;"),
                            ("start", "session.StartCapture();"),
                            ("frame", "var timer = System.Diagnostics.Stopwatch.StartNew();")]:
            if capture.count(line) != 1:
                raise RuntimeError("Review WGC instrument point " + phase)
            capture = capture.replace(line, f'Phase = "{phase}"; ' + line)
        path = target / "LightCapture"
        path.mkdir()
        (path / "GraphicsWindow.cs").write_text(capture, encoding="utf-8-sig")
        original = (src / "Build.ps1").read_text(encoding="utf-8-sig")
        block = original[original.index("$graphics = @()"):original.index("Build-LightSpaceTarget 'LightSpace.Capture")]
        line = "Build-LightSpaceTarget 'LightSpace.Agent.exe' 'LightSpace.AgentProgram' $agentSources @('/target:winexe','/nowarn:0649')"
        update("Build.ps1", ("'LightSpace.RenderProbe' $common @('/nowarn:0649')",
                             "'LightSpace.RenderProbe' $common (@('/nowarn:0649') + $graphics)"))
        update("Build.ps1", (line, block + """
if (!$graphics.Count) { throw 'Graphics test needs the Windows SDK.' }
Build-LightSpaceTarget 'LightSpace.Agent.exe' 'LightSpace.AgentProgram' $agentSources (@('/target:winexe','/nowarn:0649') + $graphics)
"""))
    for name in ("RenderProbe.cs", "Marker.cs"):
        shutil.copyfile(HERE / name, local / "Runtime" / name)
    if app_window:
        # Test capture eligibility separately from a toolbox-style window.
        # Keep WS_EX_NOACTIVATE, same owner, non-input desktop, size and pixels.
        update("Runtime/Marker.cs", ("ExStyle=0x08000080", "ExStyle=0x08040000"))


def assess(output, graphics=False):
    """Require all 16 changed, fully checked outputs. A zero process status is insufficient."""
    lines = [line.strip() for line in output.splitlines() if line.strip()]
    rows = iter(lines)
    samples = 0
    def require(condition, failure):
        if not condition:
            raise ValueError(failure)

    for pair in (0, 1, 3, 2, 2, 3, 1, 0):
        target = 2 | ((pair & 2) << 8)
        reader = 2 | ((pair & 1) << 9)
        require(next(rows, None) == f"Pair target={target:X} reader={reader:X}", "missing pair")
        for frame in range(2):
            trial = json.loads(next(rows, "{}"))
            require(trial.get("target") == target and trial.get("reader") == reader, "different masks")
            require(trial["source"]["control"] is True, "in-process drawing failed")
            if graphics:
                for kind in ("graphics", "operator_control"):
                    image = trial["observed"][kind]
                    if "error" in image:
                        require(isinstance(image["error"], str) and image["error"] and
                                re.fullmatch("[0-9A-F]{8}", image["status"]) and
                                image["phase"] in ("support", "factory", "item", "size", "device-pool-session",
                                                   "cursor", "start", "frame") and "exact" not in image,
                                "incomplete graphics error")
                    else:
                        require(image["frame"] == frame and image["api"] is True and
                                all(type(image[k]) is int and 0 <= image[k] <= 144000
                                    for k in ("hits", "wrong", "previous", "sentinel", "black")) and
                                image["exact"] is (image["hits"] == 3960 and image["wrong"] == 0 and
                                                   image["previous"] == image["sentinel"] == image["black"] == 0),
                                "invalid graphics measurement")
            for role in ("source", "observed"):
                x = trial[role]
                require(x["frame"] == frame and x["previous"] == 0, "stale frame")
                require(x["api"] is True, "PrintWindow result changed")
                if target == 514:
                    require(x["exact"] is True and x["hits"] == 3960 and
                            x["wrong"] == x["black"] == x["sentinel"] == 0, "wrong pixels")
                else:
                    require(x["exact"] is False and x["hits"] == 0 and x["wrong"] == 144000 and
                            x["black"] + x["sentinel"] == 144000, "negative control changed")
        guard = re.fullmatch(r"Foreground samples=([1-9][0-9]*) violations=0", next(rows, ""))
        require(guard is not None, "no foreground observations or foreground violation")
        samples += int(guard[1])
        require(next(rows, None) == "Handles closed=True desktop retired=True", "cleanup unverified")
    require(next(rows, None) is None, "unexpected additional results")
    return samples


def main():
    if os.name != "nt" or sys.argv[1:] not in ([CONSENT], [CONSENT, "--graphics"], [CONSENT, "--graphics", "--app-window"]):
        raise SystemExit("Requires Windows and specific permission for the isolated synthetic test. See README.md.")
    area = ROOT / "bin" / "acceptance"
    if not area.resolve().is_relative_to(ROOT):
        raise RuntimeError("Unexpected output link")
    area.mkdir(exist_ok=True, parents=True)
    with tempfile.TemporaryDirectory(prefix="marker-pair-", dir=area) as tmp:
        target = Path(tmp)
        stage(target, "--graphics" in sys.argv, "--app-window" in sys.argv)
        shell = shutil.which("pwsh.exe") or shutil.which("powershell.exe")
        if not shell:
            raise RuntimeError("Windows PowerShell required")
        built = subprocess.run([shell, "-NoLogo", "-NoProfile", "-NonInteractive", "-File",
                        "LightSpace/Build.ps1", "-CheckBuild", "-OutputDirectory", "bin/qa"],
                       cwd=target, timeout=100, creationflags=subprocess.CREATE_NO_WINDOW,
                       stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        if built.returncode:
            print(built.stdout.decode("utf-8", errors="replace"))
            return built.returncode
        run = subprocess.run([str(target / "bin/qa/MarkerPair.exe"), CONSENT],
                             cwd=target, timeout=230, creationflags=subprocess.CREATE_NO_WINDOW,
                             stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        output = run.stdout.decode("utf-8", errors="replace").replace("\r\n", "\n")
        print(output, end="", flush=True)
        if run.returncode:
            return run.returncode
        samples = assess(output, "--graphics" in sys.argv)
        if "--graphics" in sys.argv:
            print("Window style:", "app" if "--app-window" in sys.argv else "tool", "(always NOACTIVATE)")
            for field in ("graphics", "operator_control"):
                data = [json.loads(line)["observed"][field] for line in output.splitlines() if line.startswith("{")]
                exact = sum(row.get("exact") is True for row in data)
                print(f"Graphics Capture {field} returned {exact}/16 correct images. Separate from PrintWindow.")
        print(f"Confirmed local marker pattern, 16 frames, {samples} foreground observations. Diagnostic only.")
        return 0


if __name__ == "__main__":
    sys.exit(main())
