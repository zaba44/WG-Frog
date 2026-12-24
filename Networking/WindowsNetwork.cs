// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace FrogVXLAN.Siec;

/// <summary>Interfejs, ktorym Windows wysyla pakiety do VTEP-a.</summary>
public sealed record Trasa(Droga Droga, string Nazwa, string Opis, int Mtu)
{
    public bool WireGuard => Opis.Contains("WireGuard", StringComparison.OrdinalIgnoreCase)
                          || Opis.Contains("WireSock", StringComparison.OrdinalIgnoreCase);
}

public sealed record ParametryIp(int Metryka, int Mtu, bool PominTraseDomyslna);

/// <summary>Trasy, MTU, metryka i regula zapory.</summary>
public static unsafe partial class SystemSieci
{
    /// <summary>Wyzsza niz kazda zwykla karta, zeby tunel nigdy nie byl wybierany przed nia.</summary>
    public const int Metryka = 9000;

    // Reguly usuwamy po nazwie, wiec usluga ma wlasne. Inaczej zamkniecie okna zabieraloby je dzialajacym tunelom uslugi.
    private static readonly string Czyje = Usluga.InstalatorUslugi.ToJa ? ", usluga)" : ")";
    private static readonly string NazwaReguly = "FrogVXLAN (odbior VXLAN" + Czyje, NazwaRegulyWg = "FrogVXLAN (WireGuard" + Czyje;

    // MIB_IPINTERFACE_ROW (netioapi.h), 168 bajtow. Zmieniamy w nim kilka pol, reszta wraca taka, jaka przyszla.
    private const int RozmiarWiersza = 168, PoleIndeks = 16, PoleAutoMetryka = 44, PoleOgloszenia = 52, PoleDuplikaty = 56, PoleSitePrefix = 144,
                      PoleMetryka = 148, PoleMtu = 152, PolePominDomyslna = 166;

    [LibraryImport("iphlpapi.dll")] private static partial void InitializeIpInterfaceEntry(byte* row);
    [LibraryImport("iphlpapi.dll")] private static partial int GetIpInterfaceEntry(byte* row);
    [LibraryImport("iphlpapi.dll")] private static partial int SetIpInterfaceEntry(byte* row);
    [LibraryImport("iphlpapi.dll")]
    private static partial int GetBestRoute2(ulong* luid, uint indeks, byte* zrodlo, byte* cel, uint opcje, byte* trasa, byte* najlepszeZrodlo);

    /// <summary>Najlepsza trasa do adresu albo null, gdy nie ma zadnej.</summary>
    public static Trasa? ZnajdzTrase(IPAddress cel)
    {
        byte* adres = stackalloc byte[28];       // SOCKADDR_INET
        byte* zrodlo = stackalloc byte[28];
        byte* wiersz = stackalloc byte[104];     // MIB_IPFORWARD_ROW2
        new Span<byte>(adres, 28).Clear();
        *(ushort*)adres = (ushort)AddressFamily.InterNetwork;
        cel.TryWriteBytes(new Span<byte>(adres + 4, 4), out _);
        if (GetBestRoute2(null, 0, null, adres, 0, wiersz, zrodlo) != 0) return null;

        int indeks = *(int*)(wiersz + 8);
        var moj = new IPAddress(new ReadOnlySpan<byte>(zrodlo + 4, 4));
        NetworkInterface? ni = ZnajdzInterfejs(indeks);
        int mtu = Odczytaj(indeks, AddressFamily.InterNetwork)?.Mtu ?? 0;
        if (mtu < 0) mtu = 0;   // petla zwrotna ma 4294967295, czyli bez ograniczenia
        return new Trasa(new Droga(moj, indeks), ni?.Name ?? T($"interfejs {indeks}", $"interface {indeks}"), ni?.Description ?? "", mtu);
    }

    /// <summary>Sama odpowiedz, bez szukania karty, bo pyta o to co sekunde kazdy tunel.</summary>
    public static bool JestTrasa(IPAddress cel)
    {
        byte* adres = stackalloc byte[28], zrodlo = stackalloc byte[28], wiersz = stackalloc byte[104];
        bool v4 = cel.AddressFamily == AddressFamily.InterNetwork;
        new Span<byte>(adres, 28).Clear();
        *(ushort*)adres = (ushort)cel.AddressFamily;
        cel.TryWriteBytes(new Span<byte>(adres + (v4 ? 4 : 8), v4 ? 4 : 16), out _);
        return GetBestRoute2(null, 0, null, adres, 0, wiersz, zrodlo) == 0;
    }

    public static NetworkInterface? ZnajdzInterfejs(int indeks)
    {
        foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            if (IndeksIPv4(ni) == indeks) return ni;
        return null;
    }

    public static int IndeksIPv4(NetworkInterface ni)
    {
        try { return ni.GetIPProperties().GetIPv4Properties()?.Index ?? 0; }
        catch (NetworkInformationException) { return 0; }
    }

    private static int Pobierz(int indeks, AddressFamily rodzina, byte* w)
    {
        InitializeIpInterfaceEntry(w);
        *(ushort*)w = (ushort)rodzina;
        *(int*)(w + PoleIndeks) = indeks;
        return GetIpInterfaceEntry(w);
    }

    public static ParametryIp? Odczytaj(int indeks, AddressFamily rodzina)
    {
        byte* w = stackalloc byte[RozmiarWiersza];
        if (Pobierz(indeks, rodzina, w) != 0) return null;
        return new ParametryIp(*(int*)(w + PoleMetryka), *(int*)(w + PoleMtu), w[PolePominDomyslna] != 0);
    }

    /// <summary>
    /// MTU, stala wysoka metryka i pomijanie trasy domyslnej. Trasa domyslna z DHCP (albo z ogloszen IPv6)
    /// moglaby przejac ruch, po ktorym idzie sam tunel. Windows nadal pokazuje ja w tabeli tras, ale jej nie uzywa.
    /// </summary>
    public static void Ustaw(int indeks, AddressFamily rodzina, int mtu)
    {
        byte* w = stackalloc byte[RozmiarWiersza];
        int blad = Pobierz(indeks, rodzina, w);
        if (blad == 0)
        {
            if (rodzina == AddressFamily.InterNetwork) *(int*)(w + PoleSitePrefix) = 0;   // wymog SetIpInterfaceEntry
            w[PoleAutoMetryka] = 0;
            *(int*)(w + PoleMetryka) = Metryka;
            *(int*)(w + PoleMtu) = mtu;
            w[PolePominDomyslna] = 1;
            blad = SetIpInterfaceEntry(w);
        }
        if (blad != 0) throw new Win32Exception(blad);
    }

    /// <summary>Karta WireGuard: metryka automatyczna albo 0, gdy tunel ma niesc caly internet; bez ogloszen routera i szukania duplikatow.</summary>
    public static void UstawWg(int indeks, AddressFamily rodzina, int mtu, bool domyslna)
    {
        byte* w = stackalloc byte[RozmiarWiersza];
        for (int proba = 0; ; proba++)
        {
            int blad = Pobierz(indeks, rodzina, w);
            if (blad == 0)
            {
                if (rodzina == AddressFamily.InterNetwork) *(int*)(w + PoleSitePrefix) = 0;
                w[PoleAutoMetryka] = (byte)(domyslna ? 0 : 1);
                if (domyslna) *(int*)(w + PoleMetryka) = 0;
                *(int*)(w + PoleMtu) = mtu;
                *(int*)(w + PoleOgloszenia) = 0;
                *(int*)(w + PoleDuplikaty) = 0;
                blad = SetIpInterfaceEntry(w);
            }
            if (blad == 0) return;
            if (proba == 40)
            {
                if (rodzina == AddressFamily.InterNetworkV6) return;   // IPv6 bywa w Windows wylaczone
                throw new Win32Exception(blad);
            }
            Thread.Sleep(rodzina == AddressFamily.InterNetworkV6 ? 25 : 100);
        }
    }

    /// <summary>
    /// Router wysyla VXLAN ze zmiennych portow, wiec zapora Windows nie rozpozna odpowiedzi i bez reguly je odrzuci.
    /// Regula obejmuje tylko ten program, ten port i adres VTEP-a.
    /// </summary>
    public static void DodajRegule(int port, IPAddress vtep)
    {
        UsunRegule();
        var (kod, tekst) = Uruchom("netsh.exe", "advfirewall", "firewall", "add", "rule", "name=" + NazwaReguly, "dir=in", "action=allow",
            "protocol=UDP", "localport=" + port, "remoteip=" + vtep, "program=" + Environment.ProcessPath, "profile=any");
        if (kod != 0) throw new InvalidOperationException(T("Nie udało się dodać reguły zapory: ", "Could not add the firewall rule: ") + tekst);
    }

    public static void UsunRegule() => Uruchom("netsh.exe", "advfirewall", "firewall", "delete", "rule", "name=" + NazwaReguly);

    /// <summary>
    /// WireGuard otwiera port w imieniu naszego procesu. Bez wczesniejszej reguly Windows pokazuje pytanie zapory, a po jego
    /// zamknieciu sam zapisuje regule blokujaca caly program, ktora wygrywa z kazdym zezwoleniem. Port VXLAN zostaje poza
    /// ta regula, bo ma wlasna, wezsza. Obcych pakietow WireGuard i tak nie przyjmie bez klucza.
    /// </summary>
    public static void DodajReguleWg()
    {
        UsunReguleWg();
        var (kod, tekst) = Uruchom("netsh.exe", "advfirewall", "firewall", "add", "rule", "name=" + NazwaRegulyWg, "dir=in", "action=allow",
            "protocol=UDP", $"localport=1024-{Vxlan.DomyslnyPort - 1},{Vxlan.DomyslnyPort + 1}-65535", "program=" + Environment.ProcessPath, "profile=any");
        if (kod != 0) throw new InvalidOperationException(T("Nie udało się dodać reguły zapory: ", "Could not add the firewall rule: ") + tekst);
    }

    public static void UsunReguleWg() => Uruchom("netsh.exe", "advfirewall", "firewall", "delete", "rule", "name=" + NazwaRegulyWg);

    /// <summary>Czy w zaporze jest wlaczona regula blokujaca ruch przychodzacy UDP do tego programu.</summary>
    public static bool ZaporaBlokujeProgram()
    {
        using Microsoft.Win32.RegistryKey? k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules");
        return k != null && k.GetValueNames().Any(n => k.GetValue(n) is string r && ToBlokada(r, Environment.ProcessPath!));
    }

    public static bool ToBlokada(string regula, string program)
    {
        string[] p = regula.Split('|');
        bool Ma(string s) => p.Contains(s, StringComparer.OrdinalIgnoreCase);
        return Ma("Action=Block") && Ma("Active=TRUE") && Ma("Dir=In") && (Ma("Protocol=17") || !p.Any(x => x.StartsWith("Protocol=", StringComparison.OrdinalIgnoreCase)))
            && p.Any(x => x.StartsWith("App=", StringComparison.OrdinalIgnoreCase)
                       && Environment.ExpandEnvironmentVariables(x[4..]).Equals(program, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Usuwa tylko reguly, ktore znalazl ZaporaBlokujeProgram. Zezwolenia i blokady dodane recznie dla TCP zostaja.
    /// Przez COM, bo netsh nie umie wybrac regul po tym, czy blokuja.
    /// </summary>
    public static void ZdejmijBlokade()
    {
        dynamic reguly = ((dynamic)Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", true)!)!).Rules;
        var blokady = new List<dynamic>();
        foreach (dynamic r in reguly)
            if (ToBlokada((int)r.Action, (bool)r.Enabled, (int)r.Direction, (int)r.Protocol, r.ApplicationName as string, Environment.ProcessPath!)) blokady.Add(r);
        foreach (dynamic r in blokady)
        {
            // Zapora usuwa tylko po nazwie, a te bywaja takie same, takze w zezwoleniach. Stad najpierw nazwa jedyna w systemie.
            string nazwa = "WG-Frog " + Guid.NewGuid();
            r.Name = nazwa;
            reguly.Remove(nazwa);
        }
        if (ZaporaBlokujeProgram()) throw new InvalidOperationException(T("Windows nie pozwolił usunąć blokady. Sprawdź reguły przychodzące w Zaporze Windows.", "Windows did not allow the block to be removed. Check the inbound rules in Windows Firewall."));
    }

    /// <summary>To samo co wyzej, w liczbach zapory: 0 = blokada, 1 = przychodzacy, 17 = UDP, 256 = kazdy protokol.</summary>
    internal static bool ToBlokada(int akcja, bool wlaczona, int kierunek, int protokol, string? plik, string program) =>
        akcja == 0 && wlaczona && kierunek == 1 && (protokol is 17 or 256) && plik != null && Environment.ExpandEnvironmentVariables(plik).Equals(program, StringComparison.OrdinalIgnoreCase);

    /// <summary>Program systemowy bez okna; sciezka pelna, zeby nie wziac podrzuconego pliku z biezacego folderu.</summary>
    public static (int Kod, string Tekst) Uruchom(string plik, params string[] argumenty)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, plik), argumenty)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using Process p = Process.Start(psi)!;
        Task<string> wynik = p.StandardOutput.ReadToEndAsync(), bledy = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(60_000) || !Task.WaitAll([wynik, bledy], 5000))
        {
            try { p.Kill(); } catch (InvalidOperationException) { }
            return (-1, T($"{plik} nie odpowiada", $"{plik} is not responding"));
        }
        return (p.ExitCode, (wynik.Result + bledy.Result).Trim());
    }
}
