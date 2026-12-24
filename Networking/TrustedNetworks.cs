// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Serialization;

namespace FrogVXLAN.Siec;

/// <summary>
/// Zapamietana siec, na przyklad firmowa. Poznajemy ja po MAC i adresie bramy naraz: sam MAC bywa ten sam w sieci dla gosci
/// albo na routerach z VRRP, a sam adres ma co drugi router.
/// </summary>
public sealed class ZaufanaSiec
{
    [JsonPropertyName("id")] public Guid Id { get; set; } = Guid.NewGuid();
    [JsonPropertyName("nazwa")] public string Nazwa { get; set; } = "";
    [JsonPropertyName("mac")] public string Mac { get; set; } = "";
    [JsonPropertyName("brama")] public string Brama { get; set; } = "";
    [JsonPropertyName("wifi")] public string Wifi { get; set; } = "";

    /// <summary>Wystarczy nazwa Wi-Fi, niezaleznie od routera.</summary>
    [JsonPropertyName("poWifi")] public bool PoWifi { get; set; }

    public bool Pasuje(Miejsce m) => Mac.Length > 0 && Mac == m.Mac && Brama == m.Brama || PoWifi && Wifi.Length > 0 && Wifi == m.Wifi;

    [JsonIgnore] public string Opis => $"Router {Brama}, MAC {Mac}" + (PoWifi ? T($" albo Wi-Fi „{Wifi}”", $" or Wi-Fi “{Wifi}”") : "");
}

/// <summary>Jedno polaczenie komputera z siecia.</summary>
/// <param name="Mac">Pusty = router jeszcze nie odpowiedzial, <see cref="BezMac"/> = takie lacze go nie ma.</param>
public sealed record Miejsce(string Karta, string Brama, string Mac, string Wifi)
{
    public const string BezMac = "-";
    public bool DaSieZapamietac => Mac.Length > 1;
}

/// <summary>Sieci, do ktorych komputer jest podlaczony naprawde. Karty tuneli odpadaja: karta VXLAN ma brame odleglego routera.</summary>
public static unsafe partial class Otoczenie
{
    /// <param name="wifi">Czytaj tez nazwe Wi-Fi. Nowszy Windows uznaje to za pytanie o polozenie, wiec tylko gdy trzeba.</param>
    public static List<Miejsce> Czytaj(bool wifi)
    {
        var lista = new List<Miejsce>();
        foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || !Prawdziwa(ni.NetworkInterfaceType, ni.Name, ni.Description)) continue;
            IPAddress[] bramy = [.. ni.GetIPProperties().GatewayAddresses.Select(g => g.Address)];
            if (bramy.Length == 0) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Ppp or NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2)
            {
                lista.Add(new Miejsce(ni.Name, bramy[0].ToString(), Miejsce.BezMac, ""));
                continue;
            }
            IPAddress[] v4 = [.. bramy.Where(b => b.AddressFamily == AddressFamily.InterNetwork && !b.Equals(IPAddress.Any))];
            string nazwa = wifi && ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 && Guid.TryParse(ni.Id, out Guid id) ? NazwaWifi(id) : "";
            foreach (IPAddress b in v4.Length > 0 ? v4 : bramy.Where(b => b.AddressFamily == AddressFamily.InterNetworkV6).Take(1))
                lista.Add(new Miejsce(ni.Name, new IPAddress(b.GetAddressBytes()).ToString(), Mac(Indeks(ni, b.AddressFamily), b), nazwa));
        }
        return lista;
    }

    internal static bool Prawdziwa(NetworkInterfaceType typ, string nazwa, string opis) =>
        typ is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) && nazwa != InstalatorKarty.NazwaKarty
        && !new[] { "WireGuard", "WireSock", "Wintun", "TAP-" }.Any(t => opis.Contains(t, StringComparison.OrdinalIgnoreCase));

    private static int Indeks(NetworkInterface ni, AddressFamily rodzina)
    {
        try { return rodzina == AddressFamily.InterNetwork ? SystemSieci.IndeksIPv4(ni) : ni.GetIPProperties().GetIPv6Properties()?.Index ?? 0; }
        catch (NetworkInformationException) { return 0; }
    }

    [LibraryImport("iphlpapi.dll")] private static partial int GetIpNetEntry2(byte* wiersz);
    [LibraryImport("iphlpapi.dll")] private static partial int ResolveIpNetEntry2(byte* wiersz, byte* zrodlo);

    /// <summary>MAC routera na wskazanej karcie: z pamieci Windows, a gdy nie jest swiezy, z pytania do routera. Moze trwac kilka sekund. Pusty tekst = nie odpowiedzial.</summary>
    private static string Mac(int karta, IPAddress brama)
    {
        byte* w = stackalloc byte[88];   // MIB_IPNET_ROW2 (netioapi.h)
        new Span<byte>(w, 88).Clear();
        bool v4 = brama.AddressFamily == AddressFamily.InterNetwork;
        *(ushort*)w = (ushort)brama.AddressFamily;
        brama.TryWriteBytes(new Span<byte>(w + (v4 ? 4 : 8), v4 ? 4 : 16), out _);
        *(int*)(w + 28) = karta;
        const int osiagalny = 5;   // NL_NEIGHBOR_STATE; pytanie kasuje wpis, wiec nie zadajemy go bez potrzeby
        if ((GetIpNetEntry2(w) != 0 || *(int*)(w + 76) < osiagalny) && ResolveIpNetEntry2(w, null) != 0) return "";
        int n = *(int*)(w + 72);
        return n is < 1 or > 32 || new ReadOnlySpan<byte>(w + 40, n).IndexOfAnyExcept((byte)0) < 0 ? "" : Convert.ToHexString(new ReadOnlySpan<byte>(w + 40, n)).Chunk(2).Select(c => new string(c)).Aggregate((a, b) => a + ":" + b);
    }

    [LibraryImport("wlanapi.dll")] private static partial int WlanOpenHandle(uint wersja, nint _, uint* uzgodniona, nint* uchwyt);
    [LibraryImport("wlanapi.dll")] private static partial int WlanCloseHandle(nint uchwyt, nint _);
    [LibraryImport("wlanapi.dll")] private static partial int WlanQueryInterface(nint uchwyt, Guid* karta, int co, nint _, uint* ile, byte** dane, int* typ);
    [LibraryImport("wlanapi.dll")] private static partial void WlanFreeMemory(void* p);

    /// <summary>Nazwa Wi-Fi to dowolne bajty. Te, ktore nie sa tekstem, zostaja liczbami, zeby dwie rozne nazwy nie wygladaly tak samo.</summary>
    internal static string Tekst(ReadOnlySpan<byte> nazwa)
    {
        try { return new UTF8Encoding(false, true).GetString(nazwa); }
        catch (DecoderFallbackException) { return "0x" + Convert.ToHexString(nazwa); }
    }

    private static string NazwaWifi(Guid karta)
    {
        const int biezacePolaczenie = 7, dlugoscNazwy = 520;   // w WLAN_CONNECTION_ATTRIBUTES: stan, tryb i nazwa profilu, a potem DOT11_SSID
        try
        {
            uint u, ile;
            nint h;
            if (WlanOpenHandle(2, 0, &u, &h) != 0) return "";
            try
            {
                byte* d;
                if (WlanQueryInterface(h, &karta, biezacePolaczenie, 0, &ile, &d, null) != 0) return "";   // takze gdy Windows ma wylaczona lokalizacje
                try { return ile < dlugoscNazwy + 36 ? "" : Tekst(new ReadOnlySpan<byte>(d + dlugoscNazwy + 4, (int)Math.Min(32, *(uint*)(d + dlugoscNazwy)))); }
                finally { WlanFreeMemory(d); }
            }
            finally { _ = WlanCloseHandle(h, 0); }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return ""; }   // WinPE i Windows Server bez Wi-Fi
    }
}

/// <summary>
/// Pilnuje, w jakich sieciach jest komputer. Zmiane oglasza dopiero, gdy dwa odczyty mowia to samo, a na odpowiedz routera
/// czeka kilkanascie sekund. Do tego czasu obowiazuje poprzedni odczyt, wiec chwilowa przerwa niczego nie przelacza.
/// </summary>
public sealed class CzujkaSieci
{
    private const int Szybko = 2000, Spokojnie = 30_000, NaRouter = 15_000;

    internal Func<bool, List<Miejsce>> Czytaj = Otoczenie.Czytaj;
    private string? _kandydat, _czekanaNa;
    private long _nastepny, _czekaOd;
    private int _pracuje, _zmiany;

    /// <summary>Null = jeszcze nie wiadomo. Pusta lista = brak sieci.</summary>
    public volatile IReadOnlyList<Miejsce>? Miejsca;

    /// <summary>Rosnie z kazda ogloszona zmiana.</summary>
    public volatile int Wersja;

    /// <summary>Windows zglosil zmiane sieci. Z dowolnego watku.</summary>
    public void Zmiana()
    {
        Interlocked.Increment(ref _zmiany);
        Interlocked.Exchange(ref _nastepny, 0);
    }

    public void Tyknij(bool wifi)
    {
        if (Environment.TickCount64 < Interlocked.Read(ref _nastepny) || Interlocked.Exchange(ref _pracuje, 1) == 1) return;
        int zmiany = Volatile.Read(ref _zmiany);
        Task.Run(() =>
        {
            int za = Szybko;
            try
            {
                List<Miejsce> m = Czytaj(wifi);
                if (zmiany == Volatile.Read(ref _zmiany)) za = Przyjmij(m, Environment.TickCount64);   // inaczej to odczyt sprzed zmiany
            }
            catch (Exception e) when (e is NetworkInformationException or System.ComponentModel.Win32Exception) { /* karta wlasnie znikla */ }
            finally
            {
                Interlocked.Exchange(ref _nastepny, Environment.TickCount64 + za);
                if (zmiany != Volatile.Read(ref _zmiany)) Interlocked.Exchange(ref _nastepny, 0);
                Interlocked.Exchange(ref _pracuje, 0);
            }
        });
    }

    /// <summary>Zwraca, za ile milisekund czytac ponownie.</summary>
    internal int Przyjmij(List<Miejsce> m, long teraz)
    {
        // Bez MAC nie wiadomo, co to za siec. Sama brama IPv6 tez nic nie mowi, bo IPv4 z DHCP potrafi dojsc chwile pozniej.
        Miejsce[] niepewne = [.. m.Where(x => x.Mac.Length == 0 || x.Mac != Miejsce.BezMac && x.Brama.Contains(':'))];
        if (niepewne.Length > 0)
        {
            string n = string.Join('|', niepewne.Select(x => x.Karta + x.Brama));
            if (n != _czekanaNa) (_czekanaNa, _czekaOd) = (n, teraz);
            if (teraz - _czekaOd < NaRouter) return Szybko;
        }
        else _czekanaNa = null;
        string klucz = string.Join('|', m.Select(x => x.ToString()).Order());
        if (klucz != _kandydat)
        {
            _kandydat = klucz;
            return Szybko;
        }
        if (Miejsca is not { } bylo || string.Join('|', bylo.Select(x => x.ToString()).Order()) != klucz)
        {
            Miejsca = m;
            Wersja++;
        }
        return niepewne.Any(x => x.Mac.Length == 0) ? Szybko * 2 : Spokojnie;
    }

    /// <summary>Ktora z podanych sieci jest teraz. Pierwsza wartosc: true = jest, false = komputer jest gdzie indziej, null = nie wiadomo albo brak sieci.</summary>
    public (bool? Zaufana, string Nazwa) Sprawdz(IReadOnlyCollection<ZaufanaSiec> sieci)
    {
        if (Miejsca is not { Count: > 0 } m) return (null, "");
        if (sieci.FirstOrDefault(s => m.Any(s.Pasuje)) is { } jest) return (true, jest.Nazwa);
        return (m.All(x => x.Mac.Length == 0) ? null : false, "");   // zaden router nie odpowiada, wiec internetu i tak nie ma
    }
}

/// <summary>Pamiec jednego tunelu: gdzie byl ostatnio i czy od tamtej pory zdecydowal o nim uzytkownik.</summary>
public sealed class RegulaSieci
{
    public bool? Zaufana { get; private set; }

    /// <summary>Uzytkownik sam polaczyl albo rozlaczyl. Obowiazuje do wejscia do zaufanej sieci albo wyjscia z niej.</summary>
    public bool Reczna { get; private set; }

    public void Decyzja() => Reczna = true;
    public void OdNowa() => (Zaufana, Reczna) = (null, false);

    /// <summary>True = komputer wlasnie wszedl albo wyszedl (albo wiadomo to po raz pierwszy).</summary>
    public bool Ocen(bool? teraz)
    {
        if (teraz is not { } t || t == Zaufana) return false;
        if (Zaufana != null) Reczna = false;
        Zaufana = t;
        return true;
    }
}
