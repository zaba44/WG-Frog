// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
//
// Uruchamia WG-Frog.exe lezacy obok, z pelnymi prawami przekazanymi przez Harmonogram zadan.
//
// Zadanie dostaje zmienne srodowiskowe konta, a te moze zmienic kazdy program uzytkownika. .NET czyta z nich, zanim ruszy kod
// programu, jaka biblioteke wczytac (profiler, startup hooks) i gdzie rozpakowac wlasne. Dlatego program dostaje srodowisko
// zlozone od nowa: zmienne komputera, ktore zmienia tylko administrator, i kilka opisujacych konto. Ten plik nie jest w .NET,
// wiec sam tych zmiennych nie czyta.

#define UNICODE
#define _UNICODE
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <userenv.h>
#include <stdlib.h>
#include <string.h>
#include <wchar.h>

#define ILE 1024
#define DLUGOSC 32768

static wchar_t *zmienne[ILE];
static int ile;
static wchar_t folder[DLUGOSC], wartosc[DLUGOSC], polecenie[DLUGOSC], program[DLUGOSC];

static const wchar_t *const konta[] = {
    L"USERPROFILE", L"HOMEDRIVE", L"HOMEPATH", L"APPDATA", L"LOCALAPPDATA", L"USERNAME", L"USERDOMAIN", L"USERDOMAIN_ROAMINGPROFILE", L"LOGONSERVER", L"SESSIONNAME",
};
static const wchar_t *const obce[] = { L"DOTNET_", L"COMPLUS_", L"CORECLR_", L"COR_" };

static int nazwa(const wchar_t *z, const wchar_t *n)
{
    size_t d = wcslen(n);
    return _wcsnicmp(z, n, d) == 0 && z[d] == L'=';
}

static int pomin(const wchar_t *z)
{
    if (z[0] == L'=' || nazwa(z, L"TEMP") || nazwa(z, L"TMP")) return 1;
    for (int i = 0; i < _countof(konta); i++) if (nazwa(z, konta[i])) return 1;
    for (int i = 0; i < _countof(obce); i++) if (_wcsnicmp(z, obce[i], wcslen(obce[i])) == 0) return 1;
    return 0;
}

static int dodaj(const wchar_t *n, const wchar_t *w, const wchar_t *koncowka)
{
    size_t d = wcslen(n) + wcslen(w) + wcslen(koncowka) + 2;
    wchar_t *z = malloc(d * sizeof(wchar_t));
    if (!z || ile == ILE) return 0;
    wcscpy_s(z, d, n);
    if (*w || *koncowka) { wcscat_s(z, d, L"="); wcscat_s(z, d, w); wcscat_s(z, d, koncowka); }
    zmienne[ile++] = z;
    return 1;
}

static int porownaj(const void *a, const void *b) { return _wcsicmp(*(wchar_t *const *)a, *(wchar_t *const *)b); }

// Windows wymaga zmiennych po kolei, kazdej zakonczonej zerem, i jeszcze jednego zera na koncu.
static wchar_t *srodowisko(void)
{
    wchar_t *komputera;
    if (!CreateEnvironmentBlock((LPVOID *)&komputera, NULL, FALSE)) return NULL;   // bez tokenu: same zmienne komputera
    for (wchar_t *z = komputera; *z; z += wcslen(z) + 1) if (!pomin(z) && !dodaj(z, L"", L"")) return NULL;
    DestroyEnvironmentBlock(komputera);
    for (int i = 0; i < _countof(konta); i++)
    {
        DWORD d = GetEnvironmentVariableW(konta[i], wartosc, DLUGOSC);
        if (d > 0 && d < DLUGOSC && !dodaj(konta[i], wartosc, L"")) return NULL;
    }
    if (!dodaj(L"TEMP", folder, L"\\temp") || !dodaj(L"TMP", folder, L"\\temp")
        || !dodaj(L"DOTNET_BUNDLE_EXTRACT_BASE_DIR", folder, L"\\biblioteki")
        || !dodaj(L"DOTNET_EnableDiagnostics", L"0", L"")) return NULL;   // bez kanalu, ktorym inny proces moglby dolaczyc profiler
    qsort(zmienne, ile, sizeof(zmienne[0]), porownaj);
    size_t razem = 1;
    for (int i = 0; i < ile; i++) razem += wcslen(zmienne[i]) + 1;
    wchar_t *blok = calloc(razem, sizeof(wchar_t)), *p = blok;
    for (int i = 0; blok && i < ile; i++)
    {
        size_t d = wcslen(zmienne[i]) + 1;
        memcpy(p, zmienne[i], d * sizeof(wchar_t));
        p += d;
    }
    return blok;
}

// Parametry zadania ida dalej bez zmian. Pierwsze slowo wiersza polecen to nazwa tego pliku.
static const wchar_t *parametry(void)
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
    DWORD d = GetModuleFileNameW(NULL, folder, DLUGOSC);
    if (d == 0 || d >= DLUGOSC) return 2;
    wchar_t *koniec = wcsrchr(folder, L'\\');
    if (!koniec) return 2;
    *koniec = 0;
    const wchar_t *reszta = parametry();
    size_t dl = wcslen(folder);
    if (dl + 32 > DLUGOSC || dl + wcslen(reszta) + 32 > DLUGOSC) return 2;
    wcscpy_s(program, DLUGOSC, folder); wcscat_s(program, DLUGOSC, L"\\WG-Frog.exe");
    wcscpy_s(polecenie, DLUGOSC, L"\""); wcscat_s(polecenie, DLUGOSC, program); wcscat_s(polecenie, DLUGOSC, L"\" "); wcscat_s(polecenie, DLUGOSC, reszta);
    wchar_t *srod = srodowisko();
    if (!srod) return 3;
    STARTUPINFOW si = { sizeof(si) };
    PROCESS_INFORMATION pi;
    if (!CreateProcessW(program, polecenie, NULL, NULL, FALSE, CREATE_UNICODE_ENVIRONMENT, srod, folder, &si, &pi)) return (int)GetLastError();
    DWORD kod = 0;
    if (wcscmp(reszta, L"--proba") == 0)   // program sprawdza tak nowa kopie, zanim zmieni zadanie
    {
        if (WaitForSingleObject(pi.hProcess, 60000) != WAIT_OBJECT_0) { TerminateProcess(pi.hProcess, 1); kod = 1; }
        else GetExitCodeProcess(pi.hProcess, &kod);
    }
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return (int)kod;
}
