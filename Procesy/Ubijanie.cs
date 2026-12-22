// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using FrogVXLAN.Siec;

namespace FrogVXLAN.Procesy;

/// <summary>Konczenie na sile i sprzatanie po tunelach, ktore nie odpowiadaja.</summary>
public static class Ubijanie
{
    /// <summary>False, gdy proces nadal istnieje, czyli trzyma go sterownik.</summary>
    public static bool Zabij(int pid, int czekaj)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            p.Kill();
            return p.WaitForExit(czekaj);
        }
        catch (ArgumentException) { return true; }   // juz go nie ma
        catch (InvalidOperationException) { return true; }
        catch (Win32Exception) { return false; }
    }

    /// <summary>Inne procesy tego samego pliku exe. Wolac, gdy wiadomo, ze drugie okno nie dziala.</summary>
    public static List<int> Pozostale() => Procesy(Environment.ProcessPath!);

    /// <summary>Usluga dziala z wlasnego pliku, wiec sprzatanie po oknie jej nie rusza.</summary>
    public static List<int> Procesy(string plik)
    {
        var lista = new List<int>();
        foreach (Process p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(plik)))
            using (p)
            {
                try
                {
                    if (p.Id != Environment.ProcessId && string.Equals(p.MainModule?.FileName, plik, StringComparison.OrdinalIgnoreCase)) lista.Add(p.Id);
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException) { /* wlasnie sie konczy */ }
            }
        return lista;
    }

    /// <summary>
    /// Karta gasnie razem z zabitym procesem, ale Windows zostawia po niej martwy wpis, ktory przy nastepnym polaczeniu
    /// moglby zajmowac nazwe. Po grzecznym zamknieciu nie zostaje nic. Zwraca false, gdy karta nadal dziala.
    /// </summary>
    public static bool UsunPozostalaKarte(string nazwa, IEnumerable<Guid> identyfikatory)
    {
        long koniec = Environment.TickCount64 + 5000;
        while (Stan(nazwa) == OperationalStatus.Up && Environment.TickCount64 < koniec) Thread.Sleep(100);
        if (Stan(nazwa) == null) return true;
        foreach (Guid id in identyfikatory) SystemSieci.Uruchom("pnputil.exe", "/remove-device", $@"SWD\WireGuard\{id:B}");
        return Stan(nazwa) != OperationalStatus.Up;
    }

    public static bool KartaDziala(string nazwa) => Stan(nazwa) == OperationalStatus.Up;

    private static OperationalStatus? Stan(string nazwa) => NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Name == nazwa)?.OperationalStatus;
}
