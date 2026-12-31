"""Optional Qt test only. No system install and no wheel in the product."""
from pathlib import Path
from concurrent.futures import ThreadPoolExecutor
import hashlib
import os
import io
import http.client
import re
import sys
import time
import urllib.request
import zipfile

# PyQt5 is separate test software, not linked into LightSpace. PyPI release files.
WHEELS = [
    ("bdde598a3bb95022131a5c9ea62e0a96bd6fb28932cc1619fd7ba211531b7517", 6865864,
     "https://files.pythonhosted.org/packages/56/d5/68eb9f3d19ce65df01b6c7b7a577ad3bbc9ab3a5dd3491a4756e71838ec9/PyQt5-5.15.11-cp38-abi3-win_amd64.whl"),
    ("451a0799b013a970cf29d5d44de1bee6b005913762c4fad7e0cf23e149f2a280", 58405,
     "https://files.pythonhosted.org/packages/d4/20/95f71444fe3fdfdd9fb69781a5ee643be54ac642933bd721eedb577c54fa/pyqt5_sip-12.20.2-cp313-cp313-win_amd64.whl"),
    ("750b78e4dba6bdf1607febedc08738e318ea09e9b10aea9ff0d73073f11f6962", 50075158,
     "https://files.pythonhosted.org/packages/37/97/5d3b222b924fa2ed4c2488925155cd0b03fd5d09ee1cfcf7c553c11c9f66/PyQt5_Qt5-5.15.2-py3-none-win_amd64.whl"),
]
EMBEDDED = "9e35319bffedab8b36ad44d8f377cb4f1733bcec257a0b6d04d94f01486ddb38"


def unpack(data, digest, root, wheel):
    if hashlib.sha256(data).hexdigest() != digest:
        raise RuntimeError("Runtime archive has changed")
    with zipfile.ZipFile(io.BytesIO(data)) as z:
        for item in z.infolist():
            name = item.filename
            if item.is_dir():
                continue
            if wheel:
                if not re.fullmatch(
                        r"PyQt5/(__init__\.py|(QtCore|QtGui|QtWidgets|sip(\.[^/]+)?)\.pyd|"
                        r"Qt5/bin/Qt5(Core|Gui|Widgets)\.dll|Qt5/plugins/platforms/qwindows\.dll|"
                        r"Qt5/plugins/styles/qwindowsvistastyle\.dll)", name):
                    continue
            elif not re.fullmatch(r"[A-Za-z0-9_.-]+\.(dll|zip|pyd|_pth|txt)", name):
                continue
            target = root / name
            if not target.resolve().is_relative_to(root):
                raise RuntimeError("Invalid test layout")
            target.parent.mkdir(exist_ok=True, parents=True)
            with target.open("xb") as f:
                f.write(z.read(item))


def download(url, size):
    # All parts must match the requested ranges, then verify the full wheel.
    block = 2 * 1024 * 1024

    def part(start):
        end = min(start + block, size) - 1
        request = urllib.request.Request(url, headers={"Range": f"bytes={start}-{end}"})
        for attempt in range(5):
            try:
                with urllib.request.urlopen(request, timeout=45) as response:
                    if response.url != url or response.status != 206:
                        raise RuntimeError("Unexpected wheel endpoint")
                    if response.headers.get("Content-Range") != f"bytes {start}-{end}/{size}":
                        raise RuntimeError("Unexpected byte range")
                    data = response.read(end - start + 2)
                if len(data) != end - start + 1:
                    raise OSError("Incomplete wheel")
                return data
            except (OSError, http.client.IncompleteRead):
                if attempt >= 4:
                    raise
                time.sleep(2 ** attempt)

    with ThreadPoolExecutor(max_workers=4) as pool:
        return b"".join(pool.map(part, range(0, size, block)))


def main():
    root = Path(sys.argv[1]).resolve()
    if not (re.fullmatch(r"LightSpace-Task-[0-9a-f]{32}", root.name) and
            root.is_dir() and (root / "FixtureQt.exe").is_file()):
        raise RuntimeError("Requires our disposable test tree")
    cache = Path(__file__).resolve().parents[2] / "bin" / "LabKit" / "cache"
    unpack((cache / "python-3.13.17-embed-amd64.zip").read_bytes(), EMBEDDED, root, False)
    local = os.environ.get("LIGHTSPACE_TEST_QT_CACHE")
    for digest, size, url in WHEELS:
        print("Checking", url.split("/")[-1], flush=True)
        if local:
            # An explicit cache never silently falls through to a network
            # request. Both routes verify the fixed digest before extraction.
            file = Path(local) / digest
            if file.is_symlink() or not file.is_file() or file.stat().st_size != size:
                raise RuntimeError("Missing or invalid cached wheel")
            data = file.read_bytes()
        else:
            data = download(url, size)
        unpack(data, digest, root, True)
    print("Verified local embedded Python and 3 temporary PyPI archives.")


if __name__ == "__main__":
    main()
