// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Okna;
using FrogVXLAN.Procesy;
using FrogVXLAN.Usluga;
using FrogVXLAN.WireGuard;
using FrogVXLAN.Zabezpieczenia;
using Xunit;

namespace FrogVXLAN.Testy;

public class CzujnoscTesty
{
    private readonly Czujnosc _c = new();
    private long _teraz = 100_000;

    /// <summary>Kolejne sekundy: ile bajtow wyszlo i przyszlo w kazdej.</summary>
    private long? Sekundy(int ile, Func<int, (long Wyszlo, long Przyszlo)> ruch, string klucz = "a")
    {
        for (int i = 0; i < ile; i++)
        {
            var (w, p) = ruch(i);
            (_w, _p) = (_w + w, _p + p);
            _c.Dodaj([new StanWezla(klucz, _w, _p, null, null, [], 0)], _teraz += 1000);
        }
        return _c.Milczy(klucz);
    }
    private long _w, _p;

    [Fact]
    public void Wysylanie_bez_odpowiedzi_zglasza_po_dwudziestu_paru_sekundach()
    {
        Assert.Null(Sekundy(22, _ => (148, 0)));
        Assert.Equal(22, Sekundy(1, _ => (148, 0)));
        Assert.Equal(82, Sekundy(60, _ => (0, 0)));      // zostaje, choc juz nic nie wysylamy
        Assert.Null(Sekundy(1, _ => (0, 92)));           // odpowiedz
    }

    [Fact]
    public void Ruch_w_jedna_strone_nie_jest_awaria() =>    // syslog: druga strona odsyla pusty pakiet co 10 s
        Assert.Null(Sekundy(300, i => (400, i % 10 == 9 ? 32 : 0)));

    [Fact]
    public void Same_puste_pakiety_nie_wymagaja_odpowiedzi() =>
        Assert.Null(Sekundy(600, i => (i % 25 == 0 ? 64 : 32, 0)));

    [Fact]
    public void Zgubiony_pakiet_i_nowe_uzgodnienie_po_dwudziestu_sekundach_nie_alarmuja() =>
        Assert.Null(Sekundy(60, i => i switch { 0 => (96, 0), 15 => (148, 0), 20 => (148, 0), 21 => (0, 92), _ => (0, 0) }));

    [Fact]
    public void Po_uspieniu_siec_ma_czas_wrocic()
    {
        Sekundy(10, _ => (148, 0));
        _teraz += 3_600_000;
        Assert.Null(Sekundy(15, _ => (148, 0)));
        Assert.Null(Sekundy(21, _ => (148, 0)));
        Assert.NotNull(Sekundy(5, _ => (148, 0)));       // a jesli nie wrocila, to jednak awaria
    }

    [Fact]
    public void Chwilowy_brak_drogi_bez_ruchu_nie_alarmuje()
    {
        for (int i = 0; i < 60; i++) _c.Dodaj([new StanWezla("a", 0, 0, null, null, [], 0)], _teraz += 1000, _ => i is > 5 and < 15);
        Assert.Null(_c.Milczy("a"));
    }

    [Fact]
    public void Brak_drogi_do_serwera_to_tez_cisza()
    {
        for (int i = 0; i < 30; i++) _c.Dodaj([new StanWezla("a", 0, 0, null, null, [], 0)], _teraz += 1000, _ => true);
        Assert.NotNull(_c.Milczy("a"));
        Assert.True(Siec.SystemSieci.JestTrasa(System.Net.IPAddress.Loopback));
        Assert.True(Siec.SystemSieci.JestTrasa(System.Net.IPAddress.IPv6Loopback));
    }

    [Fact]
    public void Kazdy_wezel_jest_oceniany_osobno()
    {
        for (int i = 1; i <= 40; i++) _c.Dodaj([new StanWezla("zywy", i * 500, i * 500, null, null, [], 0), new StanWezla("martwy", i * 148, 0, null, null, [], 0)], _teraz += 1000);
        Assert.Null(_c.Milczy("zywy"));
        Assert.NotNull(_c.Milczy("martwy"));
    }

    [Fact]
    public void Licznik_od_zera_zaczyna_od_nowa()
    {
        Assert.NotNull(Sekundy(40, _ => (148, 0)));
        _w = 0;
        Assert.Null(Sekundy(1, _ => (0, 0)));
    }

    private static Zdarzenie[] Przebieg(Straznik s, params (Widok W, int Ile)[] kroki) =>
        [.. kroki.SelectMany(k => Enumerable.Repeat(k.W, k.Ile)).Select(w => s.Ocen(w, false)).Where(z => z != Zdarzenie.Brak)];

    [Fact]
    public void Powiadamia_o_tunelu_ktory_nie_wstal()
    {
        Assert.Empty(Przebieg(new(), (Widok.Laczy, 15), (Widok.NieOdpowiada, 29)));
        // Proby co 20 sekund nie moga zerowac licznika ani powtarzac wiadomosci.
        Assert.Equal([Zdarzenie.NieUdaloSie, Zdarzenie.Polaczone], Przebieg(new(), (Widok.Blad, 20), (Widok.Laczy, 3), (Widok.Blad, 20), (Widok.Laczy, 3), (Widok.Blad, 60), (Widok.Polaczony, 5)));
        Assert.Empty(Przebieg(new(), (Widok.Blad, 20), (Widok.Laczy, 3), (Widok.Polaczony, 5)));
        var patrzy = new Straznik();
        for (int i = 0; i < 100; i++) Assert.Equal(Zdarzenie.Brak, patrzy.Ocen(Widok.Blad, true));
        Assert.Equal(Zdarzenie.NieUdaloSie, patrzy.Ocen(Widok.Blad, false));
    }

    [Fact]
    public void Powiadamia_raz_o_zerwaniu_i_o_powrocie()
    {
        Assert.Equal([Zdarzenie.Zerwane, Zdarzenie.Wrocilo], Przebieg(new(), (Widok.Polaczony, 5), (Widok.NieOdpowiada, 2), (Widok.Bezczynny, 9), (Widok.NieOdpowiada, 50), (Widok.Bezczynny, 9), (Widok.NieOdpowiada, 50), (Widok.Polaczony, 5)));
        Assert.Empty(Przebieg(new(), (Widok.Polaczony, 5), (Widok.NieOdpowiada, 2), (Widok.Bezczynny, 9), (Widok.NieOdpowiada, 2)));
        Assert.Empty(Przebieg(new(), (Widok.Polaczony, 5), (Widok.Rozlacza, 1), (Widok.Rozlaczony, 5), (Widok.Blad, 5)));
    }

    [Fact]
    public void Dziennik_zostawia_trzy_poprzednie_pliki()
    {
        string folder = Directory.CreateTempSubdirectory("wgfrog").FullName, plik = Path.Combine(folder, "WG-Frog.log");
        try
        {
            for (int i = 1; i <= 6; i++)
            {
                PlikDziennika.Dopisz(plik, "nr " + i);
                File.AppendAllText(plik, new string('x', PlikDziennika.Limit));
            }
            PlikDziennika.Dopisz(plik, "ostatni");
            Assert.Equal(["WG-Frog.1.log", "WG-Frog.2.log", "WG-Frog.3.log", "WG-Frog.log"], Directory.GetFiles(folder).Select(Path.GetFileName).Order());
            Assert.StartsWith("ostatni", File.ReadAllText(plik));
            Assert.StartsWith("nr 6", File.ReadAllText(PlikDziennika.Numer(plik, 1)));
            Assert.StartsWith("nr 4", File.ReadAllText(PlikDziennika.Numer(plik, 3)));

            File.AppendAllText(plik, new string('x', PlikDziennika.Limit));
            using (new FileStream(PlikDziennika.Numer(plik, 2), FileMode.Open, FileAccess.Read, FileShare.Read)) PlikDziennika.Dopisz(plik, "mimo blokady");
            Assert.EndsWith("mimo blokady" + Environment.NewLine, File.ReadAllText(plik));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void Mtu_mowi_czego_dotyczy()
    {
        var t = new TunelProces(new Profil(), _ => { });
        Assert.Equal("MTU: —", KartaPolaczenia.Mtu(t));
        t.Stan = new StanTunelu { Mtu = 1420 };
        Assert.Equal("MTU: WireGuard 1420", KartaPolaczenia.Mtu(t));
        t.Stan = new StanTunelu { Mtu = 1420, VxlanMtu = 1370 };
        Assert.Equal("MTU: WireGuard 1420 · VXLAN 1370", KartaPolaczenia.Mtu(t));
    }
}

public class StartZWindowsTesty
{
    [Theory]
    [InlineData(@"C:\Narzedzia\WG-Frog\", @"C:\Narzedzia\WG-Frog")]
    [InlineData(@"C:\A & B\Żaba folder", @"C:\A & B\Żaba folder")]
    [InlineData(@"E:\", @"E:\.")]
    public void Folder_danych_wraca_z_zadania(string folder, string zapisany)
    {
        string xml = StartZWindows.Xml("S-1-5-21-1", StartZWindows.Starter, StartZWindows.Argumenty(folder)).Replace("UTF-16", "UTF-8");
        Assert.Equal(zapisany, StartZWindows.ZXml(xml)!.Dane);
        Assert.True(StartZWindows.TenSam(folder, zapisany));
    }

    [Fact]
    public void Zadanie_starej_wersji_nie_uchodzi_za_bezpieczne()
    {
        var stare = StartZWindows.ZXml(StartZWindows.Xml("S-1-5-21-1", @"C:\Narzedzia\WG-Frog.exe", "--zasobnik").Replace("UTF-16", "UTF-8"))!;
        Assert.Null(stare.Dane);
        Assert.Equal(@"C:\Narzedzia", stare.Folder);
        Assert.True(stare.Wlaczone);
        string xml = StartZWindows.Xml("S-1-5-21-1", @"C:\Narzedzia\WG-Frog.exe", "--zasobnik").Replace("UTF-16", "UTF-8");
        Assert.False(StartZWindows.ZXml(xml.Replace("HighestAvailable", "LeastPrivilege"))!.Wlaczone);
        Assert.False(StartZWindows.ZXml(xml.Replace("<Priority>", "<Enabled>false</Enabled><Priority>"))!.Wlaczone);
        // Sam parametr nie wystarcza, liczy sie uruchamiany plik.
        Assert.Null(StartZWindows.ZXml(StartZWindows.Xml("S-1-5-21-1", @"C:\Narzedzia\WG-Frog.exe", StartZWindows.Argumenty(@"C:\X")).Replace("UTF-16", "UTF-8"))!.Dane);
    }

    [Fact]
    public void Dane_bez_praw_administratora_da_sie_zapisac_i_odczytac()
    {
        string folder = Directory.CreateTempSubdirectory("wgfrog").FullName, plik = Path.Combine(folder, "a.json");
        try
        {
            Assert.True(Dane.Zapisywalny(folder));
            Dane.BezPraw(() => { ZapisPliku.Calosc(plik, [1, 2, 3]); ZapisPliku.Calosc(plik, [4]); return 0; });
            Assert.Equal([4], File.ReadAllBytes(plik));
            Assert.Equal([plik], Directory.GetFiles(folder));
            Assert.False(Dane.Zapisywalny(Environment.SystemDirectory));      // takze, gdy test dziala jako administrator
            Assert.ThrowsAny<UnauthorizedAccessException>(() => Dane.BezPraw(() => { ZapisPliku.Calosc(Path.Combine(Environment.SystemDirectory, "wgfrog-test.txt"), [1]); return 0; }));
        }
        finally { Directory.Delete(folder, true); }
    }
}
