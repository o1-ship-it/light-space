// One-shot QA plugin for a disposable, pinned AkelPad build on a private station.
#define NOMINMAX
#include <windows.h>
#include <commctrl.h>
#include <algorithm>
#include <string>
#include "AkelEdit.h"
#include "AkelDLL.h"

#if !defined(__MINGW64__) || !defined(__x86_64__)
#error Build with x86_64 MinGW.
#endif

namespace {
constexpr DWORD sentinel = 0xff00fb;
constexpr int width = 730, height = 420;
std::wstring work, file, expected;
HWND mainWindow;
UINT_PTR timer;

// Fixed little-endian fields, followed only on success by top-down BGRX pixels.
// No handles, memory addresses, window titles or arbitrary metadata leave the app.
struct Result {
    DWORD version = 0x314b5041, sample = 0, stage = 0;
    DWORD clientW = 0, clientH = 0, changed = 0, redraw = 0;
    DWORD begin = 0, lines = 0, end = 0, other = 0;
    DWORD pageW = width, line = 0, right = 0, bottom = 0, more = 0, lastLine = 0, lastChar = 0;
} result;
static_assert(sizeof(Result) == 18 * 4);

bool isolated() {
    DWORD n = 256, size = 0, input = 1;
    wchar_t user[256]{}, station[260]{}, desktop[260]{};
    USEROBJECTFLAGS flags{};
    BOOL job = FALSE;
    auto wh = GetProcessWindowStation();
    auto dh = GetThreadDesktop(GetCurrentThreadId());
    return GetUserNameW(user, &n) && !_wcsicmp(user, L"LightSpaceAgent") &&
        IsProcessInJob(GetCurrentProcess(), nullptr, &job) && job &&
        GetUserObjectInformationW(wh, UOI_FLAGS, &flags, sizeof(flags), &size) && !(flags.dwFlags & WSF_VISIBLE) &&
        GetUserObjectInformationW(wh, UOI_NAME, station, sizeof(station), &size) && !_wcsnicmp(station, L"Service-0x", 10) &&
        GetUserObjectInformationW(dh, UOI_NAME, desktop, sizeof(desktop), &size) && !_wcsnicmp(desktop, L"LightSpace_", 11) &&
        GetUserObjectInformationW(dh, UOI_IO, &input, sizeof(input), &size) && !input;
}

bool moduleAt(HMODULE module, const std::wstring& path) {
    wchar_t actual[MAX_PATH]{};
    return GetModuleFileNameW(module, actual, MAX_PATH) == path.size() && !_wcsicmp(actual, path.c_str());
}

bool local(HWND w) {
    DWORD pid = 0;
    return w && GetWindowThreadProcessId(w, &pid) == GetCurrentThreadId() && pid == GetCurrentProcessId();
}

bool active(HWND edit, AEHDOC doc) {
    EDITINFO info{};
    wchar_t type[48]{}, text[128]{};
    return isolated() && local(mainWindow) && local(edit) && IsChild(mainWindow, edit) &&
        GetAncestor(edit, GA_ROOT) == mainWindow && GetClassNameW(edit, type, 48) && !_wcsicmp(type, L"AkelEditW") &&
        SendMessageW(mainWindow, AKD_GETEDITINFO, 0, (LPARAM)&info) && info.hWndEdit == edit &&
        doc && info.hDocEdit == doc && (AEHDOC)SendMessageW(edit, AEM_GETDOCUMENT, 0, 0) == doc &&
        info.wszFile && !_wcsicmp(info.wszFile, file.c_str()) && !info.bModified &&
        SendMessageW(edit, WM_GETTEXTLENGTH, 0, 0) == (LRESULT)expected.size() &&
        SendMessageW(edit, WM_GETTEXT, 128, (LPARAM)text) > 0 && expected == text;
}

struct Surface {
    HDC dc = nullptr;
    HBITMAP bitmap = nullptr;
    HGDIOBJ old = nullptr;
    DWORD* pixels = nullptr;
    bool init(int w, int h) {
        if (w < 48 || h < 24 || w > 4096 || h > 4096 || w*h > 4400000) return false;
        BITMAPINFO info{};
        auto& b = info.bmiHeader;
        b.biSize = sizeof(b); b.biWidth = w; b.biHeight = -h;
        b.biPlanes = 1; b.biBitCount = 32; b.biCompression = BI_RGB;
        dc = CreateCompatibleDC(nullptr);
        if (dc) bitmap = CreateDIBSection(dc, &info, DIB_RGB_COLORS, (void**)&pixels, nullptr, 0);
        if (!bitmap || !pixels || !(old = SelectObject(dc, bitmap))) return false;
        std::fill(pixels, pixels+w*h, sentinel);
        return true;
    }
    ~Surface() {
        if (old) SelectObject(dc, old);
        if (bitmap) DeleteObject(bitmap);
        if (dc) DeleteDC(dc);
    }
};

DWORD CALLBACK countPaint(UINT_PTR, const AENPAINT* ev) {
    if (ev && ev->dwType == AEPNT_BEGIN) ++result.begin;
    else if (ev && ev->dwType == AEPNT_DRAWLINE) ++result.lines;
    else if (ev && ev->dwType == AEPNT_END) ++result.end;
    else ++result.other;
    return 0;
}

void measure(Surface& page) {
    EDITINFO info{};
    if (!local(mainWindow) || !SendMessageW(mainWindow, AKD_GETEDITINFO, 0, (LPARAM)&info)) return;
    auto edit = info.hWndEdit;
    auto doc = info.hDocEdit;
    if (!active(edit, doc)) return;

    result.stage = 1;
    RECT client{};
    {
        Surface base;
        if (!GetClientRect(edit, &client) || !base.init(client.right, client.bottom)) return;
        result.clientW = client.right; result.clientH = client.bottom;
        SendMessageW(edit, WM_PRINTCLIENT, (WPARAM)base.dc, PRF_CLIENT | PRF_ERASEBKGND);
        if (!GdiFlush()) return;
        for (int i = 0; i < client.right * client.bottom; ++i)
            if ((base.pixels[i] & 0xffffff) != sentinel) ++result.changed;
    }
    result.stage = 2;
    if (!active(edit, doc) || (SendMessageW(edit, AEM_GETOPTIONS, 0, 0) & AECO_NODCBUFFER)) return;
    AEPAINTCALLBACKADD add{countPaint, 0};
    auto item = (AEPAINTCALLBACK*)SendMessageW(edit, AEM_PAINTCALLBACK, AEPCB_ADD, (LPARAM)&add);
    if (!item) return;
    result.redraw = !!RedrawWindow(edit, nullptr, nullptr, RDW_INVALIDATE | RDW_ERASE | RDW_UPDATENOW | RDW_NOCHILDREN);
    SendMessageW(edit, AEM_PAINTCALLBACK, AEPCB_DEL, (LPARAM)item);

    result.stage = 3;
    if (!active(edit, doc) || !page.init(width, height)) return;
    AEPRINT p{};
    p.dwFlags = AEPRN_WRAPWORD | AEPRN_COLOREDTEXT | AEPRN_COLOREDBACKGROUND;
    p.hPrinterDC = page.dc;
    p.hEditFont = (HFONT)SendMessageW(edit, WM_GETFONT, 0, 0);
    SendMessageW(edit, AEM_GETINDEX, AEGI_FIRSTCHAR, (LPARAM)&p.crText.ciMin);
    SendMessageW(edit, AEM_GETINDEX, AEGI_LASTCHAR, (LPARAM)&p.crText.ciMax);
    auto last = p.crText.ciMax;
    if (!p.hEditFont || !p.crText.ciMin.lpLine || p.crText.ciMin.nLine || p.crText.ciMin.nCharInLine ||
        !last.lpLine || last.nLine != 2 || last.nCharInLine != 9) return;
    auto context = (AEHPRINT)SendMessageW(edit, AEM_STARTPRINTDOC, 0, (LPARAM)&p);
    if (!context) return;
    result.stage = 4;
    p.rcPageIn = {0, 0, width, height};
    result.more = !!SendMessageW(edit, AEM_PRINTPAGE, (WPARAM)context, (LPARAM)&p);
    result.line = p.nCharHeight; result.right = p.rcPageOut.right; result.bottom = p.rcPageOut.bottom;
    result.lastLine = p.crText.ciMin.nLine; result.lastChar = p.crText.ciMin.nCharInLine;
    bool complete = !result.more && !p.rcPageOut.top && !p.rcPageOut.left &&
        result.line >= 8 && result.line <= height/3 && result.bottom == 3 * result.line &&
        result.right > 0 && result.right <= width && p.crText.ciMin.lpLine == last.lpLine &&
        result.lastLine == 2 && result.lastChar == 9;
    SendMessageW(edit, AEM_ENDPRINTDOC, (WPARAM)context, (LPARAM)&p);
    if (!complete || !GdiFlush()) return;
    result.stage = 5;
    RECT after{};
    if (active(edit, doc) && GetClientRect(edit, &after) && EqualRect(&client, &after)) result.stage = 6;
}

void CALLBACK request(HWND, UINT, UINT_PTR id, DWORD) {
    if (!timer || id != timer) return;
    KillTimer(nullptr, timer);
    timer = 0;
    if (!isolated()) return;
    Surface page;
    measure(page);
    if (!isolated()) return;
    auto pending = work + L"probe.pending";
    HANDLE out = CreateFileW(pending.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (out == INVALID_HANDLE_VALUE) return;
    DWORD n = 0, size = result.bottom * width * 4;
    bool ok = WriteFile(out, &result, sizeof(result), &n, nullptr) && n == sizeof(result);
    if (ok && result.stage == 6) ok = WriteFile(out, page.pixels, size, &n, nullptr) && n == size;
    if (CloseHandle(out) && ok) MoveFileW(pending.c_str(), (work + L"probe.bin").c_str());
}
}

extern "C" __declspec(dllexport) void DllAkelPadID(PLUGINVERSION* v) {
    v->dwAkelDllVersion = AKELDLL;
    v->dwExeMinVersion3x = MAKE_IDENTIFIER(-1,-1,-1,-1);
    v->dwExeMinVersion4x = MAKE_IDENTIFIER(4,10,0,0);
    v->pPluginName = "LightSpace disposable page probe";
}

extern "C" __declspec(dllexport) void Main(PLUGINDATA* p) {
    if (!p || (p->dwSupport & PDS_GETSUPPORT) || mainWindow || !isolated() || !p->wszAkelDir || !local(p->hMainWnd)) return;
    std::wstring home = p->wszAkelDir, base = L"C:\\ProgramData\\LightSpace-Task-";
    if (home.size() != base.size()+32 || _wcsnicmp(home.c_str(), base.c_str(), base.size()) ||
        home.find_first_not_of(L"0123456789abcdef", base.size()) != std::wstring::npos ||
        !moduleAt(nullptr, home + L"\\AkelPad.exe") ||
        !moduleAt(p->hInstanceDLL, home + L"\\AkelFiles\\Plugs\\ViewProbe.dll")) return;
    // Only the QA harness can write this marker in the protected task root.
    HANDLE f = CreateFileW((home + L"\\page.request").c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr,
                           OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (f == INVALID_HANDLE_VALUE) return;
    char buf[32]{};
    DWORD got = 0;
    bool read = ReadFile(f, buf, sizeof(buf), &got, nullptr);
    CloseHandle(f);
    if (!read) return;
    std::string tag(buf, got);
    if (tag != "LS-AKEL-PAGE-A" && tag != "LS-AKEL-PAGE-B") return;
    bool a = tag.back() == 'A';
    result.sample = a ? 1 : 2;
    work = home + L"\\work\\";
    file = work + (a ? L"page-a.txt" : L"page-b.txt");
    std::wstring wide = L"H H H H H H H H H H H H", narrow = L"H H";
    expected = (a ? wide + L"\r\n" + narrow : narrow + L"\r\n" + wide) + L"\r\nPAGE 4816";
    mainWindow = p->hMainWnd;
    timer = SetTimer(nullptr, 0, 700, request);
    if (timer) p->nUnload = UD_NONUNLOAD_NONACTIVE;
}
