// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Diagnostics;
using System.Net;
using FrogVXLAN.Procesy;
using FrogVXLAN.Siec;
using FrogVXLAN.WireGuard;
using Xunit;

namespace FrogVXLAN.Testy;

public class KonfiguracjaWgTesty
{
    private static readonly string K1 = Convert.ToBase64String([.. Enumerable.Range(1, 32).Select(i => (byte)i)]);
    private static readonly string K2 = Convert.ToBase64String([.. Enumerable.Range(50, 32).Select(i => (byte)i)]);

    private static string Plik(string interfejs = "", string peer = "") => $"""
        # komentarz
        [Interface]
        PrivateKey = {K1}
        Address = 10.8.0.5/24, fd00::5/64
        DNS = 192.168.50.1, dom.lan
        {interfejs}

        [Peer]
        PublicKey={K2}
        PresharedKey = {K1}
        AllowedIPs = 10.8.0.1/32, 192.168.50.7/24 # dom
        Endpoint = vpn.example:52551
        PersistentKeepalive = 25
        {peer}
        """;

    [Fact]
    public void Czyta_typowy_plik_klienta()
    {
        KonfiguracjaWg k = KonfiguracjaWg.Parsuj("\uFEFF" + Plik("MTU = 1380\nListenPort = 1234").Replace("\n", "\r\n"));
        Assert.Equal(K1, Convert.ToBase64String(k.KluczPrywatny));
        Assert.Equal(["10.8.0.5/24", "fd00::5/64"], k.Adresy.Select(a => a.ToString()));
        Assert.Equal(["10.8.0.0/24", "fd00::/64"], k.Adresy.Select(a => a.Siec.ToString()));
        Assert.Equal([IPAddress.Parse("192.168.50.1")], k.Dns);
        Assert.Equal(["dom.lan"], k.DomenyDns);
        Assert.Equal((1380, 1234), (k.Mtu, k.PortLokalny));
        Wezel w = Assert.Single(k.Wezly);
        Assert.Equal(("vpn.example", 52551, 25), (w.Host, w.Port, w.Keepalive));
        Assert.Equal(["10.8.0.1/32", "192.168.50.0/24"], w.AllowedIPs.Select(a => a.ToString()));
        Assert.NotNull(w.KluczWspolny);
    }

    [Fact]
    public void Adres_serwera_IPv6_i_polecen_nie_wykonuje()
    {
        KonfiguracjaWg k = KonfiguracjaWg.Parsuj(Plik("PostUp = calc.exe\nTable = off").Replace("vpn.example:52551", "[2001:db8::1]:51820"));
        Assert.Equal(("2001:db8::1", 51820), (k.Wezly[0].Host, k.Wezly[0].Port));
        Assert.True(k.BezTras);
        Assert.Contains("PostUp", Assert.Single(k.Uwagi));
    }

    [Theory]
    [InlineData("MTU = abc", "MTU")]
    [InlineData("Addres = 1.2.3.4/24", "Addres")]
    [InlineData("Address = 1.2.3/24", "1.2.3/24")]
    [InlineData("Address = 1.2.3.4/33", "1.2.3.4/33")]
    [InlineData("bez znaku", "=")]
    public void Blad_wskazuje_co_jest_zle(string linia, string fragment) =>
        Assert.Contains(fragment, Assert.Throws<FormatException>(() => KonfiguracjaWg.Parsuj(Plik(linia))).Message);

    [Fact]
    public void Zly_klucz_nie_trafia_do_komunikatu()
    {
        string m = Assert.Throws<FormatException>(() => KonfiguracjaWg.Parsuj(Plik().Replace(K1, "TajnyKlucz"))).Message;
        Assert.DoesNotContain("TajnyKlucz", m);
    }

    [Fact]
    public void Klucze_sa_ukryte_w_edycji_i_wracaja_przy_zapisie()
    {
        string tekst = Plik().ReplaceLineEndings("\r\n");
        string widoczne = UkrywanieKluczy.Ukryj(tekst, out List<string> klucze);
        Assert.DoesNotContain(K1, widoczne);
        Assert.Contains(K2, widoczne);   // publiczny wolno pokazac
        KonfiguracjaWg k = KonfiguracjaWg.Parsuj(UkrywanieKluczy.Przywroc(widoczne, klucze));
        Assert.Equal(K1, Convert.ToBase64String(k.KluczPrywatny));
        Assert.Equal(K1, Convert.ToBase64String(k.Wezly[0].KluczWspolny!));
    }

    [Fact]
    public void Klucz_na_dysku_jest_zaszyfrowany()
    {
        var p = new Profil { Nazwa = "x", Tekst = Plik() };
        Assert.DoesNotContain(K1, System.Text.Json.JsonSerializer.Serialize(p));
        Assert.Equal(Plik(), p.Tekst);
    }

    [Fact]
    public void Z_VXLAN_em_domyslnie_idzie_tylko_adres_routera()
    {
        KonfiguracjaWg k = KonfiguracjaWg.Parsuj(Plik());
        Assert.Equal("10.8.0.1", Profil.ZgadnijVtep(k));
        var p = new Profil { Nazwa = "dom", Tekst = Plik(), Vxlan = new() { Vtep = "10.8.0.1" } };
        Assert.Equal(["10.8.0.1/32"], p.Trasy(k).Select(t => t.ToString()));
        p.TylkoVxlan = false;
        Assert.Equal(2, p.Trasy(k).Count);
        Assert.Null(Profil.Sprawdz("dom", Plik(), p.Vxlan));
        Assert.Contains("AllowedIPs", Profil.Sprawdz("dom", Plik(), new() { Vtep = "10.0.0.1" }));
        Assert.Contains("tego komputera", Profil.Sprawdz("dom", Plik().Replace("10.8.0.1/32", "10.8.0.0/24"), new() { Vtep = "10.8.0.5" }));
        Assert.NotNull(Profil.Sprawdz("a/b", Plik(), null));
    }
}

public class KolizjeTesty
{
    private static IPNetwork S(string s) => IPNetwork.Parse(s);

    // Uklad wziety z prawdziwego komputera: trzy tunele aplikacji WireGuard i domowa siec.
    private static readonly List<SiecZajeta> Zajete = Kolizje.Wybierz(
    [
        new(S("192.168.1.0/24"), "biuro-wg", Wlasciciel.AplikacjaWireGuard), new(S("192.168.1.255/32"), "biuro-wg", Wlasciciel.AplikacjaWireGuard),
        new(S("10.30.1.10/32"), "biuro-wg", Wlasciciel.AplikacjaWireGuard),
        new(S("10.40.5.2/32"), "serwer", Wlasciciel.AplikacjaWireGuard), new(S("10.40.5.0/24"), "serwer", Wlasciciel.AplikacjaWireGuard),
        new(S("10.0.0.0/16"), "serwer", Wlasciciel.AplikacjaWireGuard),
        new(S("0.0.0.0/0"), "Ethernet", Wlasciciel.SiecLokalna), new(S("192.168.50.0/24"), "Ethernet", Wlasciciel.SiecLokalna),
        new(S("224.0.0.0/4"), "Ethernet", Wlasciciel.SiecLokalna), new(S("169.254.0.0/16"), "Ethernet", Wlasciciel.SiecLokalna),
        new(S("ff00::/8"), "Ethernet", Wlasciciel.SiecLokalna), new(S("fe80::/64"), "Ethernet", Wlasciciel.SiecLokalna),
    ]);

    [Fact]
    public void Zgoda_na_cala_siec_dotyczy_tylko_tej_sytuacji()
    {
        IPNetwork n = S("192.168.1.0/24");
        var karta = new Kolizja(n, new(n, "Ethernet", Wlasciciel.SiecLokalna));
        var tunel = new Kolizja(n, new(n, "Frog-inny", Wlasciciel.Frog));
        var inna = new Kolizja(S("10.0.0.0/8"), new(S("10.1.0.0/16"), "Ethernet", Wlasciciel.SiecLokalna));
        HashSet<IPAddress> router = [IPAddress.Parse("192.168.50.1")], cudzy = [IPAddress.Parse("192.168.1.1")];
        string[] zgoda = [karta.KluczZgody(router)!];
        Assert.Null(tunel.KluczZgody(router));
        var (nowe, zgodne) = Kolizje.Podziel([karta, tunel, inna], zgoda, router);
        Assert.Equal([tunel, inna], nowe);
        Assert.Equal([karta], zgodne);
        Assert.Equal([karta], Kolizje.Podziel([karta], zgoda, cudzy).Nowe);   // laptop w cudzej sieci 192.168.1.x z routerem w srodku
        Assert.Empty(Kolizje.Podziel([karta], [karta.KluczZgody(cudzy)!], cudzy).Nowe);
    }

    private static string[] Z(params string[] nowe) => [.. Kolizje.Znajdz(nowe.Select(S), Zajete).Select(k => $"{k.Nowa}<>{k.Zajeta.Karta}:{k.Zajeta.Siec}")];

    [Fact]
    public void Wpisy_techniczne_nie_licza_sie_jako_zajete() =>
        Assert.Equal(["192.168.1.0/24", "10.30.1.10/32", "10.40.5.0/24", "10.0.0.0/16", "0.0.0.0/0", "192.168.50.0/24"], Zajete.Select(z => z.Siec.ToString()));

    [Fact]
    public void Znajduje_rowne_wezsze_i_szersze()
    {
        Assert.Equal(["192.168.1.0/24<>biuro-wg:192.168.1.0/24"], Z("192.168.1.0/24"));
        Assert.Equal(["10.0.5.0/24<>serwer:10.0.0.0/16"], Z("10.0.5.0/24"));
        Assert.Equal(["192.168.0.0/16<>biuro-wg:192.168.1.0/24", "192.168.0.0/16<>Ethernet:192.168.50.0/24"], Z("192.168.0.0/16"));
        Assert.Empty(Z("10.1.0.0/16", "192.168.2.0/24", "fd00::/64"));
    }

    [Fact]
    public void Caly_internet_w_tunelu_kloci_sie_tylko_z_drugim_takim_tunelem()
    {
        Assert.Empty(Z("0.0.0.0/0"));
        Assert.Empty(Z("0.0.0.0/1", "128.0.0.0/1"));
        Assert.Single(Kolizje.Znajdz([S("0.0.0.0/0")], [new(S("0.0.0.0/0"), "Frog-x", Wlasciciel.Frog)]));
    }

    [Fact]
    public void Sieci_lokalnej_nie_da_sie_rozlaczyc()
    {
        Assert.False(Kolizje.Znajdz([S("192.168.50.0/24")], Zajete)[0].DaSieRozlaczyc);
        Assert.True(Kolizje.Znajdz([S("192.168.1.0/24")], Zajete)[0].DaSieRozlaczyc);
    }

    [Fact]
    public void Zawezenie_zostawia_reszte_i_dodaje_hosty()
    {
        IPNetwork[] trasy = [S("192.168.1.0/24"), S("10.9.0.0/24")];
        Assert.Equal(["10.9.0.0/24", "192.168.1.10/32"], Kolizje.Zawez(trasy, [S("192.168.1.0/24")], [IPAddress.Parse("192.168.1.10")]).Select(t => t.ToString()));
        Assert.Throws<FormatException>(() => Kolizje.Zawez(trasy, [S("192.168.1.0/24")], [IPAddress.Parse("8.8.8.8")]));
    }

    [Fact]
    public void Propozycja_bierze_DNS_albo_router_i_omija_moj_wlasny_router()
    {
        IPNetwork[] zle = [S("192.168.1.0/24")];
        HashSet<IPAddress> nic = [], moje = [IPAddress.Parse("192.168.1.1")];
        Assert.Equal(["192.168.1.5"], Kolizje.Zaproponuj(zle, [IPAddress.Parse("192.168.1.5")], nic, []).Select(a => a.ToString()));
        Assert.Equal(["192.168.1.1"], Kolizje.Zaproponuj(zle, [], nic, []).Select(a => a.ToString()));
        Assert.Empty(Kolizje.Zaproponuj(zle, [], moje, []));
        Assert.Empty(Kolizje.Zaproponuj(zle, [], nic, [new(S("192.168.1.1/32"), "x", Wlasciciel.Frog)]));
    }

    [Fact]
    public void Odczyt_z_Windows_widzi_siec_lokalna()
    {
        List<SiecZajeta> z = Kolizje.Zajete();
        Assert.Contains(z, s => s.Kto == Wlasciciel.SiecLokalna && !Sieci.Domyslna(s.Siec));
        Assert.NotEmpty(Kolizje.Nietykalne());
    }

    [Theory]
    [InlineData("10.1.2.3", 8, "10.0.0.0/8")]
    [InlineData("10.1.2.3", 0, "0.0.0.0/0")]
    [InlineData("10.1.2.255", 25, "10.1.2.128/25")]
    [InlineData("2001:db8::ff", 121, "2001:db8::80/121")]
    public void Maska_zeruje_bity_hosta(string a, int p, string wynik) => Assert.Equal(wynik, Sieci.Utworz(IPAddress.Parse(a), p).ToString());
}

public class MikroTikTesty
{
    [Fact]
    public void Polecenia_maja_cofniecie_dla_kazdej_zmiany()
    {
        var (d, c) = MikroTik.Polecenia("Dom żaba", "10.8.0.5", new Konfiguracja { Vtep = "10.8.0.1", Vni = 46 }, "bridge", "wireguard1");
        Assert.Contains("/interface vxlan add name=vxlan-dom-zaba vni=46 port=4789", d);
        Assert.Contains("remote-ip=10.8.0.5", d);
        Assert.Contains("bridge=\"bridge\"", d);
        Assert.Contains("in-interface=\"wireguard1\"", d);
        Assert.Equal(4, d.Trim().Split('\n').Length);
        foreach (string s in new[] { "firewall filter", "bridge port", "vxlan vteps", "vxlan remove" }) Assert.Contains(s, c);
    }

    [Fact]
    public void Nazwa_nie_moze_przemycic_polecenia()
    {
        string d = MikroTik.Polecenia("x", "1.2.3.4", new Konfiguracja { Vtep = "1.2.3.1" }, "a\" [/system reboot] $x\n", "").Dodaj;
        Assert.Contains("bridge=\"a\\\" \\[/system reboot] \\$x\"", d);
    }
}

public class UbijanieTesty
{
    [Fact]
    public void Konczy_proces_i_nie_przeszkadza_mu_brak_procesu()
    {
        using Process p = Process.Start(new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1") { CreateNoWindow = true })!;
        Assert.True(Ubijanie.Zabij(p.Id, 5000));
        Assert.True(p.HasExited);
        Assert.True(Ubijanie.Zabij(p.Id, 1000));
    }
}
