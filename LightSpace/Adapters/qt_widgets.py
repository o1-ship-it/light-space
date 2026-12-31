"""Opt-in LightSpace client drawing for a PyQt5 Widgets application on Windows.

Call bridge = QtFrames(form) after form.show() in the application's GUI
thread and retain it until exit. The window must already belong to the
independent LightSpace agent. No background capture, input or network socket.
"""
import base64
import ctypes as ct
from ctypes import wintypes as w
import os
import re
import struct
import threading
import zlib

from PyQt5 import QtCore as C, QtGui as G


def _func(lib, name, result, *args):
    proc = getattr(lib, name)
    proc.restype, proc.argtypes = result, args
    return proc


_kernel = ct.WinDLL("kernel32", use_last_error=True)
_user = ct.WinDLL("user32", use_last_error=True)
_h, _n, _p = w.HANDLE, w.DWORD, ct.c_void_p
_np = ct.POINTER(_n)
_invalid = _h(-1).value
_thread = _func(_kernel, "GetCurrentThreadId", _n)
_station = _func(_user, "GetProcessWindowStation", _h)
_desktop = _func(_user, "GetThreadDesktop", _h, _n)
_info = _func(_user, "GetUserObjectInformationW", w.BOOL, _h, ct.c_int, _p, _n, _np)
_open = _func(_kernel, "OpenProcess", _h, _n, w.BOOL, _n)
_image = _func(_kernel, "QueryFullProcessImageNameW", w.BOOL, _h, _n, w.LPWSTR, _np)
_wait = _func(_kernel, "WaitForSingleObject", _n, _h, _n)
_set = _func(_user, "SetPropW", w.BOOL, _h, w.LPCWSTR, _h)
_client = _func(_user, "GetClientRect", w.BOOL, _h, ct.POINTER(w.RECT))
_make = _func(_kernel, "CreateNamedPipeW", _h, w.LPCWSTR, _n, _n, _n, _n, _n, _n, _p)
_connect = _func(_kernel, "ConnectNamedPipe", w.BOOL, _h, _p)
_pid = _func(_kernel, "GetNamedPipeClientProcessId", w.BOOL, _h, _np)
_read = _func(_kernel, "ReadFile", w.BOOL, _h, _p, _n, _np, _p)
_write = _func(_kernel, "WriteFile", w.BOOL, _h, _p, _n, _np, _p)
_flush = _func(_kernel, "FlushFileBuffers", w.BOOL, _h)
_disconnect = _func(_kernel, "DisconnectNamedPipe", w.BOOL, _h)
_close = _func(_kernel, "CloseHandle", w.BOOL, _h)


def _env():
    station, desk = _station(), _desktop(_thread())
    used, receiving = _n(), _n()
    flags = (_n * 3)()
    name = ct.create_unicode_buffer(128)
    if not (_info(station, 1, flags, 12, ct.byref(used)) and not flags[2] & 1
            and _info(desk, 6, ct.byref(receiving), 4, ct.byref(used)) and not receiving.value
            and _info(desk, 2, name, ct.sizeof(name), ct.byref(used))
            and re.fullmatch(r"LightSpace_[a-f0-9]{32}", name.value)):
        raise RuntimeError("Requires a private LightSpace application desktop")
    return name.value[-32:]


def _exact(pipe, size):
    buf, done = ct.create_string_buffer(size), _n()
    offset = 0
    while offset < size:
        if not _read(pipe, ct.byref(buf, offset), size - offset, ct.byref(done), None) or not done.value:
            raise OSError()
        offset += done.value
    return buf.raw


class QtFrames(C.QObject):
    """Serve one explicitly selected QWidget to its verified parent process."""
    request = C.pyqtSignal(object)

    def __init__(self, form):
        super().__init__()
        if form.thread() != C.QThread.currentThread() or not form.isWindow() or not form.isVisible():
            raise ValueError("Call from a visible top-level QWidget on its GUI thread")
        self._desk, self._form, self._hwnd = _env(), form, int(form.winId())
        self._broker = os.getppid()
        handle = _open(0x101000, False, self._broker)  # SYNCHRONIZE | QUERY_LIMITED_INFORMATION
        if not handle:
            raise RuntimeError("Missing LightSpace parent")
        try:
            path, n = ct.create_unicode_buffer(512), _n(512)
            if not (_image(handle, 0, path, ct.byref(n))
                    and os.path.basename(path.value).lower() == "lightspace.agent.exe"):
                raise RuntimeError("Unexpected parent")
            self.request.connect(self._render, C.Qt.QueuedConnection)
            if not _set(self._hwnd, "LightSpace.ClientPixels.1", 1):
                raise OSError("Cannot publish the client drawing capability")
            threading.Thread(target=self._serve, args=(handle,), daemon=True).start()
        except Exception:
            _close(handle)
            raise

    @C.pyqtSlot(object)
    def _render(self, request):
        event, data = request
        try:
            form, rect = self._form, w.RECT()
            if (event.is_set() or not form.isVisible() or not form.isWindow() or form.isMinimized()
                    or int(form.winId()) != self._hwnd or self._desk != _env()
                    or not _client(self._hwnd, ct.byref(rect))):
                return
            x, y = rect.right, rect.bottom
            if not (20 <= x <= 4096 and 20 <= y <= 4096 and x*y <= 4400000):
                return
            ratio = form.devicePixelRatioF()
            if abs(form.width()*ratio - x) > 1 or abs(form.height()*ratio - y) > 1:
                return
            image = G.QImage(x, y, G.QImage.Format_RGB32)
            if image.isNull():
                return
            image.setDevicePixelRatio(ratio)
            image.fill(0xffff00fb)
            form.render(image)
            data.append(image.constBits().asstring(x*y*4))
        except RuntimeError:
            pass  # Qt object was destroyed during a pending request.
        finally:
            event.set()

    def _serve(self, parent):
        name = r"\\.\pipe\LightSpace.Form." + self._desk + "." + str(os.getpid())
        # One local client only, first instance, no remote clients.
        pipe = _make(name, 0x80003, 8, 1, 65536, 256, 0, None)
        try:
            while pipe != _invalid and _wait(parent, 0) == 258:
                try:
                    pid = _n()
                    if (not _connect(pipe, None) and ct.get_last_error() != 535
                            or not _pid(pipe, ct.byref(pid)) or pid.value != self._broker or _wait(parent, 0) != 258):
                        continue
                    size = struct.unpack("<I", _exact(pipe, 4))[0]
                    if not 0 < size <= 48 or _exact(pipe, size) != str(self._hwnd).encode("ascii"):
                        continue
                    event, data = threading.Event(), []
                    self.request.emit((event, data))
                    if not event.wait(1.5) or not data:
                        event.set()
                        continue
                    encoder = zlib.compressobj(1, zlib.DEFLATED, -15)
                    packed = encoder.compress(data[0]) + encoder.flush()
                    if len(packed) > 2200000 * 4 + 65536:  # same byte limit as the manager
                        continue
                    body = base64.b64encode(packed)
                    content = struct.pack("<I", len(body)) + body
                    written = _n()
                    if _write(pipe, content, len(content), ct.byref(written), None):
                        _flush(pipe)
                except OSError:
                    pass
                finally:
                    _disconnect(pipe)
        finally:
            if pipe != _invalid:
                _close(pipe)
            _close(parent)
