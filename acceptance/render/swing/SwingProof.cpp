// JDK 21 + MSVC x64. No HWND enters or leaves this translation unit.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#define SECURITY_WIN32
#include <windows.h>
#include <security.h>
#include <secext.h>
#include <jawt_md.h>
#include <cwchar>
#include <string_view>

namespace {
using Text = std::wstring_view;

bool localAgent() {
    wchar_t account[512]{}, host[MAX_COMPUTERNAME_LENGTH + 1]{};
    ULONG count = _countof(account);
    DWORD size = _countof(host);
    if (!GetUserNameExW(NameSamCompatible, account, &count) ||
        !GetComputerNameW(host, &size) || !size) return false;
    return !_wcsnicmp(host, account, size) &&
           !_wcsicmp(account + size, L"\\LightSpaceAgent");
}

bool standardToken(HANDLE token) {
    TOKEN_ELEVATION_TYPE type{};
    TOKEN_ELEVATION elevation{};
    DWORD bytes{}, uiAccess{};
    BYTE admin[SECURITY_MAX_SID_SIZE]{};
    DWORD size = sizeof(admin);
    BOOL member = TRUE;
    return GetTokenInformation(token, TokenElevationType, &type, sizeof(type), &bytes)
        && type == TokenElevationTypeDefault
        && GetTokenInformation(token, TokenElevation, &elevation, sizeof(elevation), &bytes)
        && !elevation.TokenIsElevated
        && GetTokenInformation(token, TokenUIAccess, &uiAccess, sizeof(uiAccess), &bytes)
        && !uiAccess
        && CreateWellKnownSid(WinBuiltinAdministratorsSid, nullptr, admin, &size)
        && CheckTokenMembership(nullptr, admin, &member) && !member;
}

bool boundedJob() {
    BOOL member = FALSE;
    JOBOBJECT_EXTENDED_LIMIT_INFORMATION info{};
    if (!IsProcessInJob(GetCurrentProcess(), nullptr, &member) || !member ||
        !QueryInformationJobObject(nullptr, JobObjectExtendedLimitInformation,
                                   &info, sizeof(info), nullptr)) return false;
    const DWORD flags = info.BasicLimitInformation.LimitFlags;
    return (flags & JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE) &&
        !(flags & (JOB_OBJECT_LIMIT_BREAKAWAY_OK | JOB_OBJECT_LIMIT_SILENT_BREAKAWAY_OK));
}

bool hex(Text digits) {
    return !digits.empty() && digits.find_first_not_of(L"0123456789abcdefABCDEF") == Text::npos;
}

bool privateStation() {
    HWINSTA station = GetProcessWindowStation();
    USEROBJECTFLAGS flags{};
    wchar_t name[128]{};
    DWORD used{};
    if (!station || !GetUserObjectInformationW(station, UOI_FLAGS, &flags, sizeof(flags), &used)
        || used != sizeof(flags) || (flags.dwFlags & WSF_VISIBLE)
        || !GetUserObjectInformationW(station, UOI_NAME, name, sizeof(name), &used)) return false;
    constexpr Text prefix = L"Service-0x";
    Text s(name);
    if (s.size() <= prefix.size() || _wcsnicmp(name, prefix.data(), prefix.size()) ||
        s.back() != L'$') return false;
    s.remove_prefix(prefix.size());
    s.remove_suffix(1);
    const auto dash = s.find(L'-');
    return dash != Text::npos && hex(s.substr(0, dash)) && hex(s.substr(dash + 1));
}

bool privateDesktop(DWORD thread, wchar_t (&name)[128]) {
    HDESK desktop = GetThreadDesktop(thread);
    BOOL input = TRUE;
    DWORD used{};
    constexpr Text prefix = L"LightSpace_";
    if (!desktop || !GetUserObjectInformationW(desktop, UOI_IO, &input, sizeof(input), &used)
        || used != sizeof(input) || input
        || !GetUserObjectInformationW(desktop, UOI_NAME, name, sizeof(name), &used)) return false;
    Text s(name);
    return s.size() == prefix.size() + 32 && !_wcsnicmp(name, prefix.data(), prefix.size())
        && hex(s.substr(prefix.size()));
}

int guard() {
    HANDLE token{};
    if (OpenThreadToken(GetCurrentThread(), TOKEN_QUERY, TRUE, &token)) {
        CloseHandle(token);
        return 10;
    }
    if (GetLastError() != ERROR_NO_TOKEN || !localAgent()) return 11;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) return 12;
    const bool standard = standardToken(token);
    CloseHandle(token);
    if (!standard) return 12;
    if (!privateStation()) return 13;
    wchar_t name[128]{};
    if (!privateDesktop(GetCurrentThreadId(), name)) return 14;
    return boundedJob() ? 0 : 15;
}

struct View {
    HWND window{};
    POINT origin{};
    RECT client{};
    LONG_PTR extended{};
};

int inspect(JNIEnv* env, jobject target, View& view) {
    // Only resolve the JDK library after Java has passed the guard and loaded it.
    HMODULE jawt = GetModuleHandleW(L"jawt.dll");
    if (!jawt) return 20;
    auto getAWT = reinterpret_cast<decltype(&JAWT_GetAWT)>(GetProcAddress(jawt, "JAWT_GetAWT"));
    JAWT awt{};
    awt.version = JAWT_VERSION_9;
    if (!getAWT || !getAWT(env, &awt) || !awt.GetComponent || !awt.GetDrawingSurface ||
        !awt.FreeDrawingSurface || !target) return 21;
    auto* ds = awt.GetDrawingSurface(env, target);
    if (!ds) return 22;
    const jint lock = ds->Lock(ds);
    if (!(lock & JAWT_LOCK_ERROR)) {
        auto* info = ds->GetDrawingSurfaceInfo(ds);
        if (info) {
            auto* win = static_cast<JAWT_Win32DrawingSurfaceInfo*>(info->platformInfo);
            if (win) view.window = win->hwnd;
            ds->FreeDrawingSurfaceInfo(info);
        }
        ds->Unlock(ds);
    }
    awt.FreeDrawingSurface(ds);
    if (env->ExceptionCheck() || !view.window) return 23;

    const HWND w = view.window;
    DWORD pid{};
    const DWORD tid = GetWindowThreadProcessId(w, &pid);
    if (!tid || pid != GetCurrentProcessId()) return 24;
    wchar_t caller[128]{}, owner[128]{};
    if (!privateStation() || !privateDesktop(GetCurrentThreadId(), caller) ||
        !privateDesktop(tid, owner) || _wcsicmp(caller, owner)) return 25;
    jobject resolved = awt.GetComponent(env, w);
    if (env->ExceptionCheck() || !resolved) return 26;
    const bool exact = env->IsSameObject(resolved, target) == JNI_TRUE;
    env->DeleteLocalRef(resolved);
    if (!exact) return 27;

    const LONG_PTR style = GetWindowLongPtrW(w, GWL_STYLE);
    SetLastError(ERROR_SUCCESS);
    view.extended = GetWindowLongPtrW(w, GWL_EXSTYLE);
    if (!view.extended && GetLastError() != ERROR_SUCCESS) return 28;
    if (!(style & WS_VISIBLE) || (style & (WS_CHILD | WS_DISABLED | WS_MINIMIZE)) ||
        (view.extended & (WS_EX_LAYERED | WS_EX_TRANSPARENT)) || IsIconic(w)) return 29;
    if (!GetClientRect(w, &view.client) || !ClientToScreen(w, &view.origin) ||
        GetWindowThreadProcessId(w, &pid) != tid || pid != GetCurrentProcessId()) return 30;
    return 0;
}
}

extern "C" JNIEXPORT jint JNICALL Java_lightspace_swingqa_Trial_guard(JNIEnv*, jclass) {
    return guard();
}

extern "C" JNIEXPORT jint JNICALL Java_lightspace_swingqa_LightSpaceProbe_checkWindow(
        JNIEnv* env, jclass, jobject frame, jint width, jint height) {
    View view{};
    if (int error = inspect(env, frame, view)) return error;
    return view.client.right == width && view.client.bottom == height ? 0 : 31;
}

extern "C" JNIEXPORT jint JNICALL Java_lightspace_swingqa_Fixture_checkCover(
        JNIEnv* env, jclass, jobject rear, jobject front) {
    View a{}, b{};
    if (int error = inspect(env, rear, a)) return error;
    if (int error = inspect(env, front, b)) return error;
    if (a.window == b.window || a.origin.x != b.origin.x || a.origin.y != b.origin.y ||
        !EqualRect(&a.client, &b.client) || IsRectEmpty(&a.client)) return 32;
    // Infer relative order solely from the two windows' own topmost bands.
    return !(a.extended & WS_EX_TOPMOST) && (b.extended & WS_EX_TOPMOST) ? 0 : 33;
}
