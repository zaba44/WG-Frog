// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
//
// Starts WG-Frog.exe from the same folder with administrator rights: after sign-in Task Scheduler passes them on without a prompt, and
// the shortcuts of the installed program lead here too, so there Windows asks for consent.
//
// This process gets the environment variables of the account, and any of the user's programs can change those. Before the program's own code
// runs, .NET reads from them which library to load (profiler, startup hooks) and where to unpack its own. So the program gets an environment
// built from scratch: the computer's variables, which only an administrator can change, and a few that describe the account. This file is not
// written in .NET, so it does not read those variables itself.

#define UNICODE
#define _UNICODE
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <userenv.h>
#include <stdlib.h>
#include <string.h>
#include <wchar.h>

#define MAX_VARIABLES 1024
#define MAX_LENGTH 32768

static wchar_t *variables[MAX_VARIABLES];
static int count;
static wchar_t folder[MAX_LENGTH], value[MAX_LENGTH], command[MAX_LENGTH], program[MAX_LENGTH];

static const wchar_t *const account_names[] = {
    L"USERPROFILE", L"HOMEDRIVE", L"HOMEPATH", L"APPDATA", L"LOCALAPPDATA", L"USERNAME", L"USERDOMAIN", L"USERDOMAIN_ROAMINGPROFILE", L"LOGONSERVER", L"SESSIONNAME",
};
static const wchar_t *const runtime_prefixes[] = { L"DOTNET_", L"COMPLUS_", L"CORECLR_", L"COR_" };

static int has_name(const wchar_t *z, const wchar_t *n)
{
    size_t d = wcslen(n);
    return _wcsnicmp(z, n, d) == 0 && z[d] == L'=';
}

static int skip(const wchar_t *z)
{
    if (z[0] == L'=' || has_name(z, L"TEMP") || has_name(z, L"TMP")) return 1;
    for (int i = 0; i < _countof(account_names); i++) if (has_name(z, account_names[i])) return 1;
    for (int i = 0; i < _countof(runtime_prefixes); i++) if (_wcsnicmp(z, runtime_prefixes[i], wcslen(runtime_prefixes[i])) == 0) return 1;
    return 0;
}

static int add(const wchar_t *n, const wchar_t *w, const wchar_t *suffix)
{
    size_t d = wcslen(n) + wcslen(w) + wcslen(suffix) + 2;
    wchar_t *z = malloc(d * sizeof(wchar_t));
    if (!z || count == MAX_VARIABLES) return 0;
    wcscpy_s(z, d, n);
    if (*w || *suffix) { wcscat_s(z, d, L"="); wcscat_s(z, d, w); wcscat_s(z, d, suffix); }
    variables[count++] = z;
    return 1;
}

static int compare(const void *a, const void *b) { return _wcsicmp(*(wchar_t *const *)a, *(wchar_t *const *)b); }

// Windows requires the variables in order, each ending with a zero, and one more zero at the end.
static wchar_t *build_environment(void)
{
    wchar_t *machine;
    if (!CreateEnvironmentBlock((LPVOID *)&machine, NULL, FALSE)) return NULL;   // no token: only the variables of the computer
    for (wchar_t *z = machine; *z; z += wcslen(z) + 1) if (!skip(z) && !add(z, L"", L"")) return NULL;
    DestroyEnvironmentBlock(machine);
    for (int i = 0; i < _countof(account_names); i++)
    {
        DWORD d = GetEnvironmentVariableW(account_names[i], value, MAX_LENGTH);
        if (d > 0 && d < MAX_LENGTH && !add(account_names[i], value, L"")) return NULL;
    }
    if (!add(L"TEMP", folder, L"\\temp") || !add(L"TMP", folder, L"\\temp")
        || !add(L"DOTNET_BUNDLE_EXTRACT_BASE_DIR", folder, L"\\biblioteki")
        || !add(L"DOTNET_EnableDiagnostics", L"0", L"")) return NULL;   // without the channel another process could use to attach a profiler
    qsort(variables, count, sizeof(variables[0]), compare);
    size_t total = 1;
    for (int i = 0; i < count; i++) total += wcslen(variables[i]) + 1;
    wchar_t *block = calloc(total, sizeof(wchar_t)), *p = block;
    for (int i = 0; block && i < count; i++)
    {
        size_t d = wcslen(variables[i]) + 1;
        memcpy(p, variables[i], d * sizeof(wchar_t));
        p += d;
    }
    return block;
}

// The task's arguments are passed on unchanged. The first word of the command line is the name of this file.
static const wchar_t *arguments(void)
{
    const wchar_t *p = GetCommandLineW();
    if (*p == L'"') { p++; while (*p && *p != L'"') p++; if (*p) p++; }
    else while (*p && *p != L' ' && *p != L'\t') p++;
    while (*p == L' ' || *p == L'\t') p++;
    return p;
}

int WINAPI wWinMain(_In_ HINSTANCE h, _In_opt_ HINSTANCE hp, _In_ LPWSTR w, _In_ int s)
{
    (void)h; (void)hp; (void)w; (void)s;
    SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32);
    DWORD d = GetModuleFileNameW(NULL, folder, MAX_LENGTH);
    if (d == 0 || d >= MAX_LENGTH) return 2;
    wchar_t *slash = wcsrchr(folder, L'\\');
    if (!slash) return 2;
    *slash = 0;
    const wchar_t *rest = arguments();
    size_t length = wcslen(folder);
    if (length + 32 > MAX_LENGTH || length + wcslen(rest) + 32 > MAX_LENGTH) return 2;
    wcscpy_s(program, MAX_LENGTH, folder); wcscat_s(program, MAX_LENGTH, L"\\WG-Frog.exe");
    wcscpy_s(command, MAX_LENGTH, L"\""); wcscat_s(command, MAX_LENGTH, program); wcscat_s(command, MAX_LENGTH, L"\" "); wcscat_s(command, MAX_LENGTH, rest);
    wchar_t *environment = build_environment();
    if (!environment) return 3;
    STARTUPINFOW si = { sizeof(si) };
    PROCESS_INFORMATION pi;
    if (!CreateProcessW(program, command, NULL, NULL, FALSE, CREATE_UNICODE_ENVIRONMENT, environment, folder, &si, &pi)) return (int)GetLastError();
    DWORD code = 0;
    if (wcsncmp(rest, L"--uninstall-cleanup", 19) == 0) { WaitForSingleObject(pi.hProcess, INFINITE); GetExitCodeProcess(pi.hProcess, &code); }   // the uninstaller needs the result
    else if (wcscmp(rest, L"--proba") == 0)   // this is how the program tests a new copy before it changes the task
    {
        if (WaitForSingleObject(pi.hProcess, 60000) != WAIT_OBJECT_0) { TerminateProcess(pi.hProcess, 1); code = 1; }
        else GetExitCodeProcess(pi.hProcess, &code);
    }
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return (int)code;
}
