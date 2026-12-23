// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace FrogVXLAN.Siec;

public enum Wlasciciel { Frog, AplikacjaWireGuard, InnyTunel, SiecLokalna }

/// <summary>Siec, ktora Windows juz kieruje na jakas karte.</summary>
public sealed record SiecZajeta(IPNetwork Siec, string Karta, Wlasciciel Kto);

public sealed record Kolizja(IPNetwork Nowa, SiecZajeta Zajeta)
{
    public bool DaSieRozlaczyc => Zajeta.Kto is Wlasciciel.Frog or Wlasciciel.AplikacjaWireGuard;

    private string Gdzie => Zajeta.Kto switch
    {
        Wlasciciel.Frog => T($"tunel „{Kolizje.BezPrzedrostka(Zajeta.Karta)}”", $"the tunnel “{Kolizje.BezPrzedrostka(Zajeta.Karta)}”"),
        Wlasciciel.AplikacjaWireGuard => T($"tunel „{Zajeta.Karta}” z aplikacji WireGuard", $"the WireGuard app tunnel “{Zajeta.Karta}”"),
        Wlasciciel.InnyTunel => T($"połączenie „{Zajeta.Karta}”", $"the connection “{Zajeta.Karta}”"),
        _ => T($"sieć lokalna na karcie „{Zajeta.Karta}”", $"the local network on “{Zajeta.Karta}”"),
    };

    public bool ZSieciaLokalna => Zajeta.Kto == Wlasciciel.SiecLokalna;

    public string Opis =>
        Nowa == Zajeta.Siec && ZSieciaLokalna ? T($"{Nowa}: tę samą sieć ma też karta „{Zajeta.Karta}”. Pierwszeństwo ma tunel.", $"{Nowa}: the adapter “{Zajeta.Karta}” has the same network. The tunnel takes priority.")
        : Nowa == Zajeta.Siec ? T($"{Nowa}: tę samą sieć ma już {Gdzie}. Nie wiadomo, którędy poszedłby ruch.", $"{Nowa}: {Gdzie} already has the same network. It is unclear which way the traffic would go.")
        : Zajeta.Siec.Zawiera(Nowa) ? T($"{Nowa}: leży w sieci {Zajeta.Siec}, którą ma {Gdzie}. Nowy tunel przejąłby tę część.", $"{Nowa}: is part of {Zajeta.Siec}, which belongs to {Gdzie}. The new tunnel would take over this part.")
        : T($"{Nowa}: obejmuje sieć {Zajeta.Siec}, którą ma {Gdzie}. Ta część zostałaby tam, reszta poszłaby nowym tunelem.", $"{Nowa}: contains {Zajeta.Siec}, which belongs to {Gdzie}. That part would stay there and the rest would use the new tunnel.");

    /// <summary>To samo jako zwykla informacja, gdy uzytkownik sam tak wybral.</summary>
    public string Informacja =>
        Nowa == Zajeta.Siec || Zajeta.Siec.Zawiera(Nowa) ? T($"{Nowa} idzie przez tunel, choć jest też na karcie „{Zajeta.Karta}”.", $"{Nowa} goes through the tunnel, although it is also on “{Zajeta.Karta}”.")
        : T($"{Nowa} idzie przez tunel, a {Zajeta.Siec} zostaje na karcie „{Zajeta.Karta}”.", $"{Nowa} goes through the tunnel, while {Zajeta.Siec} stays on “{Zajeta.Karta}”.");

    /// <summary>
    /// Pod tym kluczem tunel pamieta zgode "cala siec przez tunel". Siec z routerem albo DNS tego komputera to inna sytuacja
    /// (ktos trafil do cudzej sieci o tych samych adresach), wiec ma osobna zgode. Null = z innym tunelem, tego nie zapamietujemy.
    /// </summary>
    public string? KluczZgody(IReadOnlySet<IPAddress> bramy) => !ZSieciaLokalna ? null : Nowa + (bramy.Any(b => Nowa.Contains(b)) ? "+router" : "");
}

/// <summary>Czysta logika nachodzenia sieci oraz spis tego, co jest zajete w Windows.</summary>
public static class Kolizje
{
    private const string Przedrostek = "Frog-";

    public static string BezPrzedrostka(string karta) => karta.StartsWith(Przedrostek) ? karta[Przedrostek.Length..] : karta;

    public static List<Kolizja> Znajdz(IEnumerable<IPNetwork> nowe, IEnumerable<SiecZajeta> zajete)
    {
        var lista = new List<Kolizja>();
        SiecZajeta[] z = [.. zajete];
        foreach (IPNetwork n in nowe.Distinct())
            foreach (SiecZajeta s in z)
            {
                if (!Sieci.Nachodzi(n, s.Siec)) continue;
                // Caly internet w tunelu zawsze ustepuje dokladniejszym sieciom, wiec kloci sie tylko z drugim takim tunelem.
                if (Sieci.Domyslna(n) != Sieci.Domyslna(s.Siec)) continue;
                if (Sieci.Domyslna(n) && s.Kto == Wlasciciel.SiecLokalna) continue;
                lista.Add(new Kolizja(n, s));
            }
        return lista;
    }

    /// <summary>Sieci z tabeli tras, bez wpisow technicznych i bez tych, ktore zawieraja sie w innych na tej samej karcie.</summary>
    public static List<SiecZajeta> Zajete(params string[] pominKarty)
    {
        var karty = new Dictionary<int, (string Nazwa, Wlasciciel Kto)>();
        HashSet<string> uslugi = [.. TunelAplikacji.Dzialajace()];
        foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || pominKarty.Contains(ni.Name)) continue;
            bool wg = ni.Description.StartsWith("WireGuard", StringComparison.OrdinalIgnoreCase);
            Wlasciciel kto = wg && ni.Name.StartsWith(Przedrostek) ? Wlasciciel.Frog
                : wg && uslugi.Contains(ni.Name) ? Wlasciciel.AplikacjaWireGuard
                : wg || ni.NetworkInterfaceType is NetworkInterfaceType.Ppp or NetworkInterfaceType.Tunnel
                    || ni.Description.Contains("Wintun", StringComparison.OrdinalIgnoreCase) || ni.Description.Contains("TAP-", StringComparison.OrdinalIgnoreCase)
                    ? Wlasciciel.InnyTunel : Wlasciciel.SiecLokalna;
            foreach (int i in Indeksy(ni)) karty[i] = (ni.Name, kto);
        }
        return Wybierz(Trasy.Wszystkie().Where(t => karty.ContainsKey(t.Interfejs)).Select(t => new SiecZajeta(t.Siec, karty[t.Interfejs].Nazwa, karty[t.Interfejs].Kto)));
    }

    public static List<SiecZajeta> Wybierz(IEnumerable<SiecZajeta> trasy) =>
        [.. trasy.Where(t => !Techniczna(t.Siec)).GroupBy(t => t.Karta).SelectMany(g =>
        {
            SiecZajeta[] s = [.. g.Distinct()];
            return s.Where(a => !s.Any(b => b != a && !Sieci.Domyslna(b.Siec) && b.Siec.Zawiera(a.Siec)));
        })];

    private static bool Techniczna(IPNetwork s)
    {
        byte[] b = s.BaseAddress.GetAddressBytes();
        if (s.BaseAddress.AddressFamily == AddressFamily.InterNetwork)
            return b[0] is 127 || b[0] >= 224 || b[0] == 169 && b[1] == 254;
        return b[0] == 0xFF || b[0] == 0xFE && (b[1] & 0xC0) == 0x80 || IPAddress.IsLoopback(s.BaseAddress);
    }

    private static IEnumerable<int> Indeksy(NetworkInterface ni)
    {
        int v4 = SystemSieci.IndeksIPv4(ni), v6 = 0;
        try { v6 = ni.GetIPProperties().GetIPv6Properties()?.Index ?? 0; }
        catch (NetworkInformationException) { }
        return new[] { v4, v6 }.Where(i => i != 0).Distinct();
    }

    /// <summary>Kolizje tunelu, ktory dopiero ma sie polaczyc: jego tras oraz podsieci adresu, gdy zadna trasa jej nie obejmuje.</summary>
    public static List<Kolizja> Nowego(List<IPNetwork> trasy, IPNetwork[] adresy, List<SiecZajeta> zajete) =>
        Znajdz([.. trasy, .. adresy.Where(a => !trasy.Any(x => !Sieci.Domyslna(x) && x.Zawiera(a)))], zajete);

    public static List<IPAddress> WybranePoprzednio(Profil p, IPNetwork[] kolidujace, IReadOnlySet<IPAddress> nietykalne) =>
        [.. p.OstatnieAdresy.Select(IPAddress.Parse).Where(a => kolidujace.Any(s => s.Contains(a)) && !nietykalne.Contains(a))];

    /// <summary>Opis bledu dla adresow /32, ktore maja isc w tunel, albo null.</summary>
    public static string? SprawdzAdresy(IEnumerable<IPAddress> lista, List<IPNetwork> trasy, IReadOnlySet<IPAddress> nietykalne, List<SiecZajeta> zajete)
    {
        foreach (IPAddress a in lista)
        {
            if (nietykalne.Contains(a)) return T($"{a} to adres tego komputera albo jego routera lub serwera DNS. Po skierowaniu go w tunel mógłby zniknąć internet.", $"{a} is the address of this computer, its router or its DNS server. Sending it into the tunnel could cut off the internet.");
            if (zajete.Find(s => Sieci.PojedynczyHost(s.Siec) && s.Siec.BaseAddress.Equals(a)) is { } z) return T($"{a} jest już kierowany na kartę „{z.Karta}”.", $"{a} is already routed to the adapter “{z.Karta}”.");
            if (!trasy.Any(s => s.Contains(a))) return T($"{a} nie należy do AllowedIPs tego tunelu.", $"{a} is not in this tunnel's AllowedIPs.");
        }
        return null;
    }

    /// <summary>Oddziela pokrycia, na ktore uzytkownik juz sie zgodzil.</summary>
    public static (List<Kolizja> Nowe, List<Kolizja> Zgodne) Podziel(IEnumerable<Kolizja> kolizje, IReadOnlyCollection<string> zgody, IReadOnlySet<IPAddress> bramy)
    {
        ILookup<bool, Kolizja> l = kolizje.ToLookup(k => k.KluczZgody(bramy) is { } klucz && zgody.Contains(klucz));
        return ([.. l[false]], [.. l[true]]);
    }

    /// <summary>Routery i serwery DNS zwyklych kart.</summary>
    public static HashSet<IPAddress> Bramy(params string[] pominKarty) => Adresy(false, pominKarty);

    /// <summary>Adresy, ktorych nie wolno skierowac w tunel: moje wlasne, bramy i serwery DNS zwyklych kart.</summary>
    public static HashSet<IPAddress> Nietykalne(params string[] pominKarty) => Adresy(true, pominKarty);

    private static HashSet<IPAddress> Adresy(bool wlasne, string[] pominKarty)
    {
        var zbior = new HashSet<IPAddress>();
        foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || pominKarty.Contains(ni.Name)) continue;
            IPInterfaceProperties w = ni.GetIPProperties();
            if (wlasne) zbior.UnionWith(w.UnicastAddresses.Select(a => a.Address));
            zbior.UnionWith(w.GatewayAddresses.Select(a => a.Address));
            if (w.GatewayAddresses.Count > 0) zbior.UnionWith(w.DnsAddresses);
        }
        zbior.Remove(IPAddress.Any);
        zbior.Remove(IPAddress.IPv6Any);
        return zbior;
    }

    /// <summary>
    /// Zastepuje kolidujace sieci pojedynczymi adresami. Dokladniejsza trasa /32 wygrywa z cala siecia drugiego tunelu,
    /// wiec oba moga dzialac naraz. Adres spoza AllowedIPs jest bledem, bo WireGuard i tak by go nie przepuscil.
    /// </summary>
    public static List<IPNetwork> Zawez(IReadOnlyCollection<IPNetwork> trasy, IEnumerable<IPNetwork> kolidujace, IEnumerable<IPAddress> hosty)
    {
        HashSet<IPNetwork> zle = [.. kolidujace];
        List<IPNetwork> wynik = [.. trasy.Where(t => !zle.Contains(t))];
        foreach (IPAddress h in hosty)
        {
            if (!trasy.Any(t => t.Contains(h))) throw new FormatException(T($"Adres {h} nie należy do AllowedIPs tego tunelu.", $"The address {h} is not in this tunnel's AllowedIPs."));
            wynik.Add(Sieci.Host(h));
        }
        return [.. wynik.Distinct()];
    }

    /// <summary>Co wpisac jako propozycje: serwery DNS i router z kolidujacych sieci, o ile nie sa zajete.</summary>
    public static List<IPAddress> Zaproponuj(IEnumerable<IPNetwork> kolidujace, IEnumerable<IPAddress> znane, ISet<IPAddress> nietykalne, IEnumerable<SiecZajeta> zajete)
    {
        HashSet<IPAddress> hosty = [.. zajete.Where(z => Sieci.PojedynczyHost(z.Siec)).Select(z => z.Siec.BaseAddress)];
        IPAddress[] zn = [.. znane];
        var wynik = new List<IPAddress>();
        foreach (IPNetwork s in kolidujace.Distinct().Where(s => !Sieci.Domyslna(s)))
        {
            IPAddress[] w = [.. zn.Where(s.Contains)];
            wynik.AddRange((w.Length > 0 ? w : [Sieci.Pierwszy(s)]).Where(a => !nietykalne.Contains(a) && !hosty.Contains(a)));
        }
        return [.. wynik.Distinct()];
    }
}
