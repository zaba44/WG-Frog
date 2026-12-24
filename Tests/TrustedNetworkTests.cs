// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net.NetworkInformation;
using System.Text.Json;
using FrogVXLAN.Procesy;
using FrogVXLAN.Siec;
using FrogVXLAN.Usluga;
using Xunit;

namespace FrogVXLAN.Testy;

public sealed class SieciTesty : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("wgfrog").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    private static readonly ZaufanaSiec Firma = new() { Id = new Guid(9, 0, 0, new byte[8]), Nazwa = "Firma", Mac = "AA:BB:CC:00:00:01", Brama = "192.168.1.1", Wifi = "BIURO" };
    private static readonly Miejsce WFirmie = new("Ethernet", "192.168.1.1", "AA:BB:CC:00:00:01", ""), WHotelu = new("Wi-Fi", "192.168.1.1", "00:00:00:00:00:02", "Hotel");

    [Fact]
    public void Poznaje_siec_po_mac_i_adresie_bramy()
    {
        Assert.True(Firma.Pasuje(WFirmie));
        Assert.False(Firma.Pasuje(WHotelu));                                              // ten sam adres, inny router
        Assert.False(Firma.Pasuje(WFirmie with { Brama = "192.168.50.1" }));              // ten sam router, siec dla gosci
        Assert.False(Firma.Pasuje(WHotelu with { Wifi = "BIURO" }));                      // nazwa tylko za zgoda
        var poWifi = new ZaufanaSiec { Mac = Firma.Mac, Brama = Firma.Brama, Wifi = "BIURO", PoWifi = true };
        Assert.True(poWifi.Pasuje(WHotelu with { Wifi = "BIURO" }));
        Assert.False(new ZaufanaSiec { PoWifi = true }.Pasuje(new Miejsce("x", "", "", "")));   // puste do pustego
    }

    [Fact]
    public void Karty_tuneli_sie_nie_licza()
    {
        Assert.True(Otoczenie.Prawdziwa(NetworkInterfaceType.Ethernet, "Ethernet", "Intel(R) Ethernet"));
        Assert.True(Otoczenie.Prawdziwa(NetworkInterfaceType.Wireless80211, "Wi-Fi", "Intel(R) Wi-Fi 6"));
        Assert.False(Otoczenie.Prawdziwa(NetworkInterfaceType.Ethernet, "FrogVXLAN", "TAP-Windows Adapter V9"));
        Assert.False(Otoczenie.Prawdziwa(NetworkInterfaceType.Ethernet, InstalatorKarty.NazwaKarty, "cokolwiek"));
        Assert.False(Otoczenie.Prawdziwa((NetworkInterfaceType)53, "Frog-dom", "WireGuard Tunnel"));
    }

    [Fact]
    public void Prawdziwy_odczyt_podaje_mac_routera()
    {
        foreach (Miejsce m in Otoczenie.Czytaj(true).Where(m => m.DaSieZapamietac)) Assert.Matches("^([0-9A-F]{2}:)+[0-9A-F]{2}$", m.Mac);
    }

    [Fact]
    public void Czujka_oglasza_dopiero_pewna_zmiane()
    {
        var c = new CzujkaSieci();
        Assert.Null(c.Sprawdz([Firma]).Zaufana);
        c.Przyjmij([WFirmie], 0);
        Assert.Null(c.Miejsca);                                                            // jeden odczyt to za malo
        c.Przyjmij([WFirmie], 2000);
        Assert.Equal((true, "Firma"), c.Sprawdz([Firma]));
        c.Przyjmij([], 4000); c.Przyjmij([WFirmie], 6000); c.Przyjmij([WFirmie], 8000);     // chwilowa przerwa
        Assert.Equal(1, c.Wersja);
        Miejsce milczy = WHotelu with { Mac = "" };
        for (int t = 10_000; t < 25_000; t += 2000) c.Przyjmij([milczy], t);
        Assert.True(c.Sprawdz([Firma]).Zaufana);                                           // router jeszcze milczy, wiec bez zmian
        c.Przyjmij([milczy], 25_000); c.Przyjmij([milczy], 27_000);
        Assert.Null(c.Sprawdz([Firma]).Zaufana);                                           // milczy na dobre: nie wiadomo, gdzie jestesmy
        c.Przyjmij([milczy, new("Modem", "0.0.0.0", Miejsce.BezMac, "")], 28_000); c.Przyjmij([milczy, new("Modem", "0.0.0.0", Miejsce.BezMac, "")], 29_000);
        Assert.False(c.Sprawdz([Firma]).Zaufana);
        c.Przyjmij([], 30_000); c.Przyjmij([], 32_000);
        Assert.Null(c.Sprawdz([Firma]).Zaufana);                                           // brak sieci to nie "poza firma"
        c.Przyjmij([new("Ethernet", "fe80::1", "AA:BB:CC:00:00:09", "")], 34_000); c.Przyjmij([new("Ethernet", "fe80::1", "AA:BB:CC:00:00:09", "")], 36_000);
        Assert.Null(c.Sprawdz([Firma]).Zaufana);                                           // IPv4 moze dojsc pozniej
    }

    private static async Task<bool> Czekaj(Action tyknij, Func<bool> gotowe, int ms = 20_000)
    {
        for (long koniec = Environment.TickCount64 + ms; !gotowe(); await Task.Delay(20))
        {
            if (Environment.TickCount64 > koniec) return false;
            tyknij();
        }
        return true;
    }

    [Fact]
    public async Task Zmiana_w_trakcie_odczytu_nie_przepada()
    {
        int odczyty = 0;
        using var wejscie = new SemaphoreSlim(0);
        var c = new CzujkaSieci { Czytaj = _ => { odczyty++; wejscie.Wait(); return []; } };
        c.Tyknij(false);
        Assert.True(SpinWait.SpinUntil(() => odczyty == 1, 20_000));
        c.Zmiana();
        wejscie.Release(2);
        Assert.True(await Czekaj(() => c.Tyknij(false), () => odczyty == 2, 1900));        // krocej niz zwykly odstep miedzy odczytami
    }

    [Fact]
    public void Reczna_decyzja_trwa_do_zmiany_sieci()
    {
        var r = new RegulaSieci();
        r.Decyzja();
        Assert.True(r.Ocen(true));
        Assert.True(r.Reczna);                     // pierwszy odczyt to nie zmiana sieci
        Assert.False(r.Ocen(null));
        Assert.False(r.Ocen(true));
        Assert.True(r.Ocen(false));
        Assert.False(r.Reczna);
    }

    private static WpisUslugi Wpis(params ZaufanaSiec[] sieci)
    {
        string k = Convert.ToBase64String(new byte[32]);
        return new() { Id = new Guid(1, 0, 0, new byte[8]), Nazwa = "biuro", Sieci = [.. sieci], Tekst = $"[Interface]\r\nPrivateKey = {k}\r\nAddress = 10.8.1.2/32\r\n[Peer]\r\nPublicKey = {k}\r\nAllowedIPs = 10.8.1.0/24\r\nEndpoint = 127.0.0.1:9\r\n" };
    }

    private PracaUslugi Praca(List<string> polaczone) => new(_folder)
    {
        Planuj = (p, _, _) => new Zlecenie { Nazwa = p.Nazwa },
        Laczenie = (t, z) => { polaczone.Add(t.Profil.Nazwa); t.Faza = Faza.Polaczony; return Task.CompletedTask; },
    };

    [Fact]
    public async Task Usluga_rozlacza_w_zaufanej_i_laczy_poza_nia()
    {
        List<string> polaczone = [];
        PracaUslugi p = Praca(polaczone);
        p.Czujka.Czytaj = _ => throw new NetworkInformationException();                   // test sam podaje, gdzie jest
        async Task Gdzie(Miejsce? m, int polaczen, Faza faza)
        {
            p.Czujka.Miejsca = m == null ? [] : [m];
            bool jest = await Czekaj(p.Tyknij, () => polaczone.Count == polaczen && Stan() == faza);
            for (int i = 0; i < 3; i++) { p.Tyknij(); await Task.Delay(40); }              // i tak ma zostac
            Assert.Equal((polaczen, faza, true), (polaczone.Count, Stan(), jest));
        }
        Faza Stan() => p.Wykonaj(new Rozkaz { Co = Rozkaz.Stan }).Tunele.Single().Faza is var f && f == Faza.NieOdpowiada ? Faza.Polaczony : f;   // udawany tunel nie wysyla meldunkow
        Rozkaz Co(string co) => new() { Co = co, Id = Wpis().Id, Zlecenie = new Zlecenie() };

        p.Wykonaj(new Rozkaz { Co = Rozkaz.Ustaw, Wpis = Wpis(Firma), Sila = true });
        p.Tyknij(); Thread.Sleep(50);
        Assert.Empty(polaczone);                                                           // nie wiadomo jeszcze, gdzie jestesmy
        await Gdzie(WFirmie, 0, Faza.Rozlaczony);
        await Gdzie(WHotelu, 1, Faza.Polaczony);
        await Gdzie(null, 1, Faza.Polaczony);                                              // brak sieci niczego nie rusza
        await Gdzie(WFirmie, 1, Faza.Rozlaczony);

        p.Wykonaj(Co(Rozkaz.Polacz));                                                      // recznie w firmie
        await Gdzie(WFirmie, 2, Faza.Polaczony);
        await Gdzie(WHotelu, 2, Faza.Polaczony);
        await Gdzie(WFirmie, 2, Faza.Rozlaczony);                                          // po powrocie znow rzadzi regula

        await Gdzie(WHotelu, 3, Faza.Polaczony);
        p.Wykonaj(Co(Rozkaz.Rozlacz));                                                     // recznie poza firma
        p.ZmianaSieci();
        await Task.Delay(2100);
        await Gdzie(WHotelu, 3, Faza.Rozlaczony);

        PracaUslugi n = Praca(polaczone);                                                  // usluga od nowa w tym samym miejscu
        n.Wczytaj();
        n.Czujka.Czytaj = p.Czujka.Czytaj;
        p = n;
        await Gdzie(WHotelu, 3, Faza.Rozlaczony);
        await Gdzie(WFirmie, 3, Faza.Rozlaczony);
        await Gdzie(WHotelu, 4, Faza.Polaczony);
    }

    [Fact]
    public async Task Oddawany_tunel_czeka_na_okno()
    {
        List<string> polaczone = [];
        PracaUslugi p = Praca(polaczone);
        p.Czujka.Czytaj = _ => throw new NetworkInformationException();
        p.Czujka.Miejsca = [WHotelu];
        p.Wykonaj(new Rozkaz { Co = Rozkaz.Ustaw, Wpis = Wpis(Firma) });                   // okno jeszcze go nie rozlaczylo u siebie
        for (int i = 0; i < 5; i++) { p.Tyknij(); await Task.Delay(50); }
        Assert.Empty(polaczone);
        p.Czujka.Miejsca = [WFirmie]; p.Tyknij();
        p.Czujka.Miejsca = [WHotelu];
        Assert.True(await Czekaj(p.Tyknij, () => polaczone.Count == 1));
    }

    [Fact]
    public void Rozne_nazwy_wifi_zostaja_rozne()
    {
        Assert.Equal("Żaba", Otoczenie.Tekst("Żaba"u8));
        Assert.NotEqual(Otoczenie.Tekst([0xFF, 0x41]), Otoczenie.Tekst([0xFE, 0x41]));
    }

    [Fact]
    public async Task Wybor_sieci_dziala_od_razu()
    {
        List<string> polaczone = [];
        PracaUslugi p = Praca(polaczone);
        p.Czujka.Czytaj = _ => throw new NetworkInformationException();
        p.Czujka.Miejsca = [WFirmie];
        p.Wykonaj(new Rozkaz { Co = Rozkaz.Ustaw, Wpis = Wpis(), Sila = true });
        Assert.True(await Czekaj(p.Tyknij, () => polaczone.Count == 1));
        p.Wykonaj(new Rozkaz { Co = Rozkaz.Ustaw, Wpis = Wpis(Firma) });
        Assert.True(await Czekaj(p.Tyknij, () => p.Wykonaj(new Rozkaz { Co = Rozkaz.Stan }).Tunele.Single().Faza == Faza.Rozlaczony));
    }

    [Fact]
    public void Zapis_i_skrot_pamietaja_sieci()
    {
        var m = new Magazyn { ZaufaneSieci = [Firma], Tunele = [new Profil { Nazwa = "a", NieWSieciach = [Firma.Id, Guid.NewGuid()], LaczPrzyStarcie = true }] };
        Magazyn n = JsonSerializer.Deserialize<Magazyn>(JsonSerializer.Serialize(m))!;
        Assert.True(n.Tunele[0].PilnujeSieci);
        Assert.Equal("Firma", n.SieciDla(n.Tunele[0]).Single().Nazwa);                     // nieznana siec po prostu odpada
        Assert.Equal(Wpis(Firma).Skrot(), Wpis(Firma).Skrot());
        Assert.NotEqual(Wpis(Firma).Skrot(), Wpis().Skrot());
    }
}
