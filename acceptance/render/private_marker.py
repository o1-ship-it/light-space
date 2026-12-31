"""Opt-in synthetic control on a new non-interactive station. Never an application runner."""
from pathlib import Path
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import pair


def stage(target, extended):
    pair.stage(target, graphics=True)
    tree = target / "LightSpace"

    def edit(name, before, after):
        path = tree / name
        text = path.read_text(encoding="utf-8-sig")
        if text.count(before) != 1:
            raise RuntimeError("Ambiguous test patch in " + name)
        path.write_text(text.replace(before, after), encoding="utf-8-sig")

    source = tree / "Runtime/RenderProbe.cs"
    original = source.read_text(encoding="utf-8-sig")
    # Retain only the job limits from the interactive control. No handle
    # transfer or launch capability in this worker. All windows are its own.
    anchor = '        [DllImport("user32.dll", SetLastError=true)]\n        private static extern bool UserHandleGrantAccess'
    if original.count(anchor) != 1:
        raise RuntimeError("Review fixture boundary")
    source.write_text(original[:original.index(anchor)] + "    }\n}\n", encoding="utf-8-sig")
    harness = (HERE / "PrivateMarker.cs").read_text(encoding="utf-8-sig")
    if extended:
        harness = "#define PRIVATE_EXTENDED\n" + harness
        edit("Station/PrivateStation.cs", "desktop == null ? 0x2006A :", "desktop == null ? 0x2026A :")
    (tree / "Runtime/PrivateMarker.cs").write_text(harness, encoding="utf-8-sig")
    # On a non-interactive station a shown top-level window may return false
    # from IsWindowVisible. Check the window style AND keep the observation.
    edit("Runtime/Marker.cs", "private Marker()", """[DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr h,int k);
        private Marker()""")
    edit("Runtime/Marker.cs", "!IsWindowVisible(hwnd)", "(GetWindowLong(hwnd,-16)&0x50000000)!=0x10000000")
    edit("Runtime/Marker.cs", 'self["control"]=baseline["exact"];', '''self["control"]=baseline["exact"];
                            self["visible"]=IsWindowVisible(window.Handle);
                            self["graphics"]=GraphicsSample(window.Handle,me,label,window.frame);''')


def assess(output, extended):
    """Reproduce the measured baseline. Stop and review any different outcome."""
    def require(ok, message):
        if not ok:
            raise ValueError(message)

    rows = iter(line.strip() for line in output.splitlines() if line.strip())
    samples = 0
    initial = 0x6026A if extended else 0x6006A
    for requested in ((0, 2, 514, 514, 2, 0) if extended else (0, 2, 2, 0)):
        masks = json.loads(next(rows, "{}"))
        require(masks == dict(before=initial, after=requested or initial, requested=requested),
                "Unexpected effective handle rights")
        for index in range(2):
            trial = json.loads(next(rows, "{}"))
            require(trial.get("frame") == index and trial["control"] is True, "In-process drawing failed")
            require(trial["visible"] is False and trial["api"] is True and trial["exact"] is False and
                    trial["sentinel"] == trial["wrong"] == 144000 and
                    trial["hits"] == trial["previous"] == trial["black"] == 0, "PrintWindow result changed")
            image = trial["graphics"]
            require(image.get("phase") == "support" and image.get("status") == "80070424" and
                    image.get("error") and "exact" not in image, "WGC result changed")
        guard = re.fullmatch(r"foreground observed=([1-9][0-9]*) violations=0", next(rows, ""))
        require(guard, "Missing foreground observations or a violation")
        samples += int(guard[1])
    require(next(rows, None) == "Workers disposed" and next(rows, None) is None, "Missing cleanup or extra output")
    return samples


def main():
    if os.name != "nt" or sys.argv[1:] != ["--only-dedicated-private-marker"]:
        raise SystemExit("Specific consent required. Read README.md before use.")
    area = pair.ROOT / "bin" / "acceptance"
    if not area.resolve().is_relative_to(pair.ROOT):
        raise RuntimeError("Unexpected output link")
    area.mkdir(exist_ok=True, parents=True)
    samples = 0
    for extended in (False, True):
        with tempfile.TemporaryDirectory(prefix="private-only-", dir=area) as temporary:
            folder = Path(temporary)
            stage(folder, extended)
            shell = shutil.which("pwsh.exe") or shutil.which("powershell.exe")
            if not shell:
                raise RuntimeError("Windows PowerShell required")
            subprocess.run([shell, "-NoLogo", "-NoProfile", "-NonInteractive", "-File",
                            "LightSpace/Build.ps1", "-CheckBuild", "-OutputDirectory", "bin/qa"],
                           cwd=folder, timeout=100, check=True, creationflags=subprocess.CREATE_NO_WINDOW)
            print("Private synthetic", extended, flush=True)
            run = subprocess.run([str(folder / "bin/qa/MarkerPair.exe"), "--fresh-private-marker"],
                                 cwd=folder, timeout=130, creationflags=subprocess.CREATE_NO_WINDOW,
                                 stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
            output = run.stdout.decode("utf-8", errors="replace").replace("\r\n", "\n")
            print(output, flush=True)
            run.check_returncode()
            samples += assess(output, extended)
    print(f"Reproduced private-station results. 20 frames, {samples} foreground observations. Diagnostic only.")


if __name__ == "__main__":
    main()
