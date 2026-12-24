// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FrogVXLAN.Siec;

/// <summary>Tunele oficjalnej aplikacji WireGuard. Kazdy jest usluga Windows "WireGuardTunnel$nazwa".</summary>
public static unsafe partial class TunelAplikacji
{
    private const string Przedrostek = "WireGuardTunnel$";
    private const int SC_MANAGER_CONNECT = 1, SERVICE_QUERY_STATUS = 4, SERVICE_STOP = 0x20, SERVICE_CONTROL_STOP = 1, SERVICE_STOPPED = 1;

    private struct Stan
    {
        public int Typ, Biezacy, Przyjmuje, KodWin32, KodUslugi, Punkt, Czekaj, Pid, Flagi;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "OpenSCManagerW", SetLastError = true)]
    private static partial nint OpenSCManager(char* komputer, char* baza, int dostep);
    [LibraryImport("advapi32.dll", EntryPoint = "OpenServiceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenService(nint menedzer, string nazwa, int dostep);
    [LibraryImport("advapi32.dll")]
    private static partial int CloseServiceHandle(nint uchwyt);
    [LibraryImport("advapi32.dll", SetLastError = true)]
    private static partial int QueryServiceStatusEx(nint usluga, int poziom, void* bufor, int rozmiar, int* potrzebne);
    [LibraryImport("advapi32.dll", SetLastError = true)]
    private static partial int ControlService(nint usluga, int polecenie, void* stan);

    private static T Z<T>(string usluga, int dostep, Func<nint, T> praca)
    {
        nint m = OpenSCManager(null, null, SC_MANAGER_CONNECT), u = 0;
        try
        {
            if (m != 0) u = OpenService(m, usluga, dostep);
            return u != 0 ? praca(u) : throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        finally
        {
            if (u != 0) CloseServiceHandle(u);
            if (m != 0) CloseServiceHandle(m);
        }
    }

    private static Stan Sprawdz(nint u)
    {
        Stan s;
        int potrzebne;
        return QueryServiceStatusEx(u, 0, &s, sizeof(Stan), &potrzebne) != 0 ? s : throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    /// <summary>Proces uslugi albo 0, gdy nie dziala lub jej nie ma.</summary>
    public static int Pid(string usluga)
    {
        try { return Z(usluga, SERVICE_QUERY_STATUS, u => Sprawdz(u).Pid); }
        catch (Win32Exception) { return 0; }
    }

    public static List<string> Dzialajace()
    {
        var lista = new List<string>();
        using RegistryKey? k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        foreach (string n in k?.GetSubKeyNames() ?? [])
        {
            if (!n.StartsWith(Przedrostek, StringComparison.OrdinalIgnoreCase)) continue;
            try { if (Z(n, SERVICE_QUERY_STATUS, u => Sprawdz(u).Biezacy) != SERVICE_STOPPED) lista.Add(n[Przedrostek.Length..]); }
            catch (Win32Exception) { /* usluga wlasnie znika */ }
        }
        return lista;
    }

    /// <summary>Prosi usluge o zatrzymanie, a gdy ta nie reaguje, konczy jej proces. Tylko na wyrazne klikniecie.</summary>
    public static void Zatrzymaj(string nazwa, Action<string> dziennik)
    {
        bool zatrzymana = false;
        int pid = Z(Przedrostek + nazwa, SERVICE_QUERY_STATUS | SERVICE_STOP, u =>
        {
            int p = Sprawdz(u).Pid;
            byte* smiec = stackalloc byte[64];
            ControlService(u, SERVICE_CONTROL_STOP, smiec);   // blad tez prowadzi do zabicia procesu ponizej
            for (int i = 0; i < 50 && !(zatrzymana = Sprawdz(u).Biezacy == SERVICE_STOPPED); i++) Thread.Sleep(200);
            return p;
        });
        if (zatrzymana)
        {
            dziennik(T($"Tunel „{nazwa}” aplikacji WireGuard zatrzymany.", $"The WireGuard app tunnel “{nazwa}” was stopped."));
            return;
        }
        dziennik(T($"Tunel „{nazwa}” aplikacji WireGuard nie reaguje, kończę jego proces.", $"The WireGuard app tunnel “{nazwa}” is not responding; ending its process."));
        if (pid == 0 || !Procesy.Ubijanie.Zabij(pid, 5000))
            throw new InvalidOperationException(T($"Procesu tunelu „{nazwa}” nie da się zakończyć. Trzyma go sterownik, pomoże tylko restart Windows.", $"The process of the tunnel “{nazwa}” cannot be ended. The driver is holding it; only restarting Windows will help."));
        dziennik(T($"Proces tunelu „{nazwa}” zakończony siłą.", $"The process of the tunnel “{nazwa}” was killed."));
    }
}
