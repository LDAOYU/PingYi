#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <wchar.h>

// Load the packaged Python interpreter in this process. Isolated mode and the
// adjacent ._pth file keep the worker independent of the user's Python setup.
static wchar_t exe[32768], runtime[32768], dll[32768];

int wmain(void) {
    DWORD n = GetModuleFileNameW(NULL, exe, ARRAYSIZE(exe));
    if (!n || n >= ARRAYSIZE(exe)) return 2;
    wcscpy_s(runtime, ARRAYSIZE(runtime), exe);
    wchar_t *p = wcsrchr(runtime, L'\\');
    if (!p) return 2;
    p[1] = L'\0';
    if (wcscat_s(runtime, ARRAYSIZE(runtime), L"runtime")) return 2;
    if (!SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32 | LOAD_LIBRARY_SEARCH_USER_DIRS)
        || !AddDllDirectory(runtime) || !SetCurrentDirectoryW(runtime)) return 3;
    wcscpy_s(dll, ARRAYSIZE(dll), runtime);
    if (wcscat_s(dll, ARRAYSIZE(dll), L"\\python312.dll")) return 3;
    HMODULE python = LoadLibraryW(dll);
    if (!python) return 4;
    typedef int (__cdecl *PythonMain)(int, wchar_t **);
    PythonMain run = (PythonMain)GetProcAddress(python, "Py_Main");
    if (!run) return 5;
    wchar_t *args[] = {exe, L"-I", L"-B", L"-X", L"utf8", L"-u", L"-m", L"worker", NULL};
    return run(ARRAYSIZE(args)-1, args);
}
