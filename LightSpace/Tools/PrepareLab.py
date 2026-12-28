"""Build local embedded Python + document libraries, without pip or system installation."""
from pathlib import Path
from urllib.parse import urlsplit
import argparse
import hashlib
import subprocess
import tempfile
import zipfile

project = Path(__file__).resolve().parents[2]
source = project / 'LightSpace' / 'Lab'
output = project / 'bin' / 'LabKit'
parser = argparse.ArgumentParser()
parser.add_argument('--cache', type=Path, default=output / 'cache')
parser.add_argument('--offline', action='store_true', help='only read verified local archives')
parser.add_argument('--native', action='store_true', help='also prepare the x64 C / C++ toolchain')
args = parser.parse_args()
args.cache.mkdir(parents=True, exist_ok=True)
output.mkdir(parents=True, exist_ok=True)


def checked_inputs(lock):
    for line in (source / lock).read_text(encoding='utf-8').splitlines():
        digest, url = line.split()
        remote = urlsplit(url)
        if remote.scheme != 'https' or remote.netloc not in (
                'www.python.org', 'files.pythonhosted.org', 'github.com', 'raw.githubusercontent.com'):
            raise ValueError('Unexpected runtime source')
        location = args.cache / Path(remote.path).name
        if not location.is_file() and not args.offline:
            with tempfile.TemporaryDirectory(dir=args.cache) as stage:
                download = Path(stage) / 'artifact'
                subprocess.run(['curl.exe', '-q', '-fsSL', '--retry', '3', '--retry-all-errors', '--proto',
                                '=https', '--max-time', '900', url, '-o', str(download)], check=True)
                if hashlib.sha256(download.read_bytes()).hexdigest() != digest:
                    raise ValueError('Unexpected download: ' + location.name)
                download.replace(location)
        if hashlib.sha256(location.read_bytes()).hexdigest() != digest:
            raise ValueError('Unexpected archive: ' + location.name)
        yield location


def add(archive, path, data):
    if any(part in ('.', '..', '') for part in path.split('/')) or any(c in path for c in '\\:'):
        raise ValueError('Invalid archive path')
    if path.casefold() in names:
        raise ValueError('Duplicate entry: ' + path)
    names.add(path.casefold())
    entry = zipfile.ZipInfo(path)
    entry.create_system = 0
    archive.writestr(entry, data, compress_type=zipfile.ZIP_DEFLATED, compresslevel=6)


def native_member(p):
    if p.startswith(('include/', 'x86_64-w64-mingw32/lib/', 'lib/clang/23/include/')) and not p.endswith('.idl'):
        return True
    if p.startswith('x86_64-w64-mingw32/share/mingw32/COPYING'):
        return True
    if p.startswith('bin/'):
        return p[4:] in ('clang.exe', 'clang++.exe', 'clang-23.exe', 'ld.lld.exe', 'libLLVM-23.dll',
                         'libc++.dll', 'libunwind.dll', 'libwinpthread-1.dll', 'libclang-cpp.dll')
    return p in ('LICENSE.TXT', 'lib/clang/23/lib/windows/libclang_rt.builtins-x86_64.a')


def prepare(name, lock, native=False):
    names.clear()
    with tempfile.TemporaryDirectory(dir=output) as tmp:
        build = Path(tmp) / name
        with zipfile.ZipFile(build, 'w') as archive:
            for location in checked_inputs(lock):
                print(location.name)
                if location.suffix == '.ttf':
                    add(archive, 'fonts/NotoSansSC.ttf', location.read_bytes())
                    continue
                if location.suffix == '.txt':
                    add(archive, 'fonts/OFL.txt', location.read_bytes())
                    continue
                with zipfile.ZipFile(location) as pkg:
                    for item in pkg.infolist():
                        if item.is_dir() or item.filename == 'pythonw.exe':
                            continue
                        path = item.filename
                        if native:
                            path = path.split('/', 1)[1]
                            if not native_member(path):
                                continue
                        add(archive, path, pkg.read(item))
            if not native:
                add(archive, 'lightspace_docs.py', (source / 'lightspace_docs.py').read_bytes().replace(b'\r\n', b'\n'))
            add(archive, lock, (source / lock).read_bytes().replace(b'\r\n', b'\n'))
            recipe = Path(__file__).read_bytes().replace(b'\r\n', b'\n')
            add(archive, 'recipe.sha256', hashlib.sha256(recipe).hexdigest().encode('ascii'))
        digest = hashlib.sha256(build.read_bytes()).hexdigest()
        build.replace(output / build.name)
        print(len(names), 'entries, SHA256', digest)


names = set()
prepare('LightSpace.Lab.zip', 'runtime.lock')
if args.native:
    prepare('LightSpace.Native.zip', 'native.lock', native=True)
