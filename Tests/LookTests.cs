// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Drawing;
using System.Net;
using System.Windows.Forms;
using FrogVXLAN.Kontrolki;
using FrogVXLAN.Okna;
using FrogVXLAN.Procesy;
using FrogVXLAN.Siec;
using FrogVXLAN.Usluga;
using FrogVXLAN.WireGuard;
using Xunit;

namespace FrogVXLAN.Testy;

[Collection("sejf")]   // wspolna skala i motyw
public class WygladTesty
{
    [Theory]
    [InlineData(Faza.Rozlaczony, false, null, 0, null, false, Widok.Rozlaczony)]
    [InlineData(Faza.Laczenie, false, null, 0, null, false, Widok.Laczy)]
    [InlineData(Faza.Laczenie, true, null, 0, null, false, Widok.Zawieszony)]
    [InlineData(Faza.NieOdpowiada, false, 5L, 99, 1L, false, Widok.Zawieszony)]
    [InlineData(Faza.Polaczony, false, null, 3, 1L, false, Widok.Laczy)]              // jeszcze czekamy na pierwsza odpowiedz
    [InlineData(Faza.Polaczony, false, null, 20, 1L, false, Widok.NieOdpowiada)]
    [InlineData(Faza.Polaczony, false, null, 900, 500L, false, Widok.NieOdpowiada)]   // WireGuard przestal probowac, ale nigdy nie odpowiedzial
    [InlineData(Faza.Polaczony, false, null, 20, null, false, Widok.Bezczynny)]       // nic nie wyszlo, wiec nikt nie mial odpowiadac
    [InlineData(Faza.Polaczony, false, 179L, 900, 1L, false, Widok.Polaczony)]
    [InlineData(Faza.Polaczony, false, 40L, 900, 1L, true, Widok.NieOdpowiada)]       // uzgodnienie swieze, ale serwer juz milczy
    [InlineData(Faza.Polaczony, false, 600L, 900, 400L, true, Widok.NieOdpowiada)]    // alarm nie gasnie od samej ciszy
    [InlineData(Faza.Polaczony, false, 600L, 900, 400L, false, Widok.Bezczynny)]
    public void Ocenia_stan(Faza f, bool ponownie, long? uzgodnienie, long odStartu, long? odWyslania, bool milczy, Widok wynik) =>
        Assert.Equal(wynik, Ocena.Stan(f, ponownie, true, uzgodnienie, odStartu, odWyslania, milczy));

    [Fact]
    public void Pomiar_liczy_predkosc_i_przerwy()
    {
        var p = new Pomiar();
        var a = new StanTunelu { Odebrane = 1000, Wyslane = 100 };
        p.Dodaj(a, 10_000);
        Assert.Empty(p.Probki);
        p.Dodaj(a, 11_000);                                                      // ten sam meldunek, zegary sie minely
        Assert.Empty(p.Probki);
        p.Dodaj(new StanTunelu { Odebrane = 5000, Wyslane = 100 }, 12_000);
        Assert.Equal((2000d, 0d), p.Teraz);
        Assert.Equal(12_000, p.OstatniOdbior);
        p.Dodaj(null, 15_000);
        Assert.Null(p.Probki.Last());
        p.Dodaj(new StanTunelu { Odebrane = 10, Wyslane = 10 }, 16_000);         // licznik od zera po ponownym polaczeniu
        Assert.Equal(2, p.Probki.Count);
        for (int i = 1; i < 100; i++) p.Dodaj(new StanTunelu { Odebrane = 10 + i, Wyslane = 10 }, 16_000 + i * 1000);
        Assert.Equal(Pomiar.Ile, p.Probki.Count);
    }

    [Fact]
    public void Zadanie_startu_jest_poprawnym_xml()
    {
        var x = System.Xml.Linq.XDocument.Parse(StartZWindows.Xml("S-1-5-21-1", @"C:\A & B\WG-Frog.exe", StartZWindows.Argumenty(@"D:\Moje & Twoje\WG-Frog\")).Replace("UTF-16", "UTF-8"));
        Assert.Contains(x.Descendants(), e => e.Name.LocalName == "Command" && e.Value == @"C:\A & B\WG-Frog.exe");
        Assert.Contains(x.Descendants(), e => e.Name.LocalName == "RunLevel" && e.Value == "HighestAvailable");
    }

    [Fact]
    public void Stary_zapis_tuneli_daje_domyslne_ustawienia()
    {
        Magazyn m = System.Text.Json.JsonSerializer.Deserialize<Magazyn>("""{"tunele":[{"id":"7f0c1a52-0000-0000-0000-000000000001","nazwa":"DOM","vxlan":{"vtep":"10.8.0.1","vni":47}}]}""")!;
        Assert.True(m.Ustawienia.KrzyzykChowa);
        Assert.False(m.Ustawienia.ListaSzczegolowa);
        Assert.False(m.Tunele[0].LaczPrzyStarcie);
        Assert.False(m.Tunele[0].Ulubiony);
        Assert.Equal(47u, m.Tunele[0].Vxlan!.Vni);
    }

    // Zrzuty wszystkich ekranow z wymyslonymi danymi. Zmienna WGFROG_ZRZUTY = folder; bez niej test tylko sprawdza, czy ekrany sie buduja.

    private static TunelProces Tunel(string nazwa, int nr, bool vxlan, Faza faza, long? uzgodnienie, long odebrane, long wyslane, bool start = false)
    {
        string klucz = Convert.ToBase64String(new byte[32]);
        var p = new Profil
        {
            Nazwa = nazwa, LaczPrzyStarcie = start, Most = "LAN_BIURO", InterfejsWg = "wg_biuro",
            Tekst = $"[Interface]\r\nPrivateKey = {klucz}\r\nAddress = 10.{nr}.0.2/32\r\n\r\n[Peer]\r\nPublicKey = {klucz}\r\nAllowedIPs = 10.{nr}.0.0/24\r\nEndpoint = {nazwa.ToLowerInvariant().Replace('ł', 'l')}.example.com:51820\r\n",
            Vxlan = vxlan ? new Konfiguracja { Vtep = $"10.{nr}.0.1", Vni = 82 } : null,
        };
        var t = new TunelProces(p, _ => { });
        var los = new Random(nr);
        long teraz = Environment.TickCount64 - 70_000, o = odebrane / 2, w = wyslane / 2;
        for (int i = 0; i < 62 && faza == Faza.Polaczony; i++, teraz += 1000)
        {
            if (uzgodnienie is < 180) (o, w) = (o + (long)(600_000 * (1 + Math.Sin(i * 0.3)) + los.Next(300_000)), w + los.Next(150_000, 400_000));
            else if (uzgodnienie == null) w += 148;
            t.Pomiar.Dodaj(new StanTunelu { Odebrane = o, Wyslane = w }, teraz);
        }
        t.Faza = faza;
        t.UstawOd(DateTime.Now.AddMinutes(-37 * nr));
        if (faza is Faza.Polaczony or Faza.NieOdpowiada)
            t.Stan = new StanTunelu { Uzgodnienie = uzgodnienie, Odebrane = odebrane, Wyslane = wyslane, Mtu = 1420, VxlanMtu = vxlan ? 1370 : 0, KluczPubliczny = klucz, Vxlan = vxlan ? "Działa" : null, VxlanDziala = vxlan && uzgodnienie < 180, VxlanAdres = vxlan ? "10.82.0.12/24" : "", VxlanLiczniki = "wysłane 820, odebrane 615" };
        return t;
    }

    [Fact]
    public void Powrot_na_liste_z_rozwinietym_dziennikiem()
    {
        Exception? blad = null;
        var watek = new Thread(() =>
        {
            try
            {
                TunelProces[] t = [Tunel("Biuro", 1, true, Faza.Polaczony, 18, 882_900_992, 132_120_576)];
                using var okno = new GlowneOkno(t, Motyw.Jasny) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) };
                okno.Show();
                ((IOkno)okno).SzczegolyRozwiniete = true;
                t[0].Kolizja = string.Join(" ", Enumerable.Repeat("tekst dluzszy niz pole", 200));
                for (int i = 0; i < 3; i++)
                {
                    okno.PokazUstawienia();
                    Application.DoEvents();
                    okno.PokazDoTestu(new StronaTuneli(okno));
                    Application.DoEvents();
                }
                Assert.Contains(Wszystkie(okno).OfType<TextBox>(), p => p.Multiline && p.ScrollBars == ScrollBars.Vertical);
            }
            catch (Exception e) { blad = e; }
        });
        watek.SetApartmentState(ApartmentState.STA);
        watek.Start();
        watek.Join();
        if (blad != null) throw new InvalidOperationException(blad.ToString());
    }

    [Fact]
    public void Ekrany_sie_rysuja()
    {
        string? folder = Environment.GetEnvironmentVariable("WGFROG_ZRZUTY");
        float skala = float.TryParse(Environment.GetEnvironmentVariable("WGFROG_SKALA"), out float s) ? s / 100 : 1;
        Exception? blad = null;
        var watek = new Thread(() =>
        {
            try { foreach (Motyw m in new[] { Motyw.Jasny, Motyw.Ciemny }) { Narysuj(folder, m, skala); DlugaLista(folder, m, skala); } }
            catch (Exception e) { blad = e; }
        });
        watek.SetApartmentState(ApartmentState.STA);
        watek.Start();
        watek.Join();
        if (blad != null) throw new InvalidOperationException(blad.ToString());
    }

    private static IEnumerable<Control> Wszystkie(Control c) => c.Controls.Cast<Control>().SelectMany(d => Wszystkie(d).Prepend(d));

    /// <summary>51 tuneli: kolejnosc, szukanie, filtry i to, ze po rozlaczeniu znika wykres.</summary>
    private static void DlugaLista(string? folder, Motyw motyw, float skala)
    {
        List<TunelProces> t = [.. Enumerable.Range(1, 48).Select(i => Tunel($"KLIENT_{49 - i:00}", i, false, Faza.Rozlaczony, null, 0, 0)),
            Tunel("ZAKLAD_SERWIS_BARDZO_DLUGA_NAZWA", 50, false, Faza.Polaczony, 18, 882_900_992, 132_120_576), Tunel("Magazyn", 51, false, Faza.Polaczony, null, 0, 9_000), Tunel("Biuro", 52, false, Faza.Polaczony, 600, 5_000, 9_000)];
        t[10].Profil.Ulubiony = t[48].Profil.Ulubiony = true;
        t[11].Profil.LaczPrzyStarcie = true;
        using var okno = new GlowneOkno(t, motyw) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) };
        if (skala != 1) okno.UstawSkale(skala);
        okno.Show();
        var w = (IOkno)okno;
        var strona = Wszystkie(okno).OfType<StronaTuneli>().Single();
        string[] Widac() => [.. Wszystkie(strona).OfType<WierszTunelu>().Where(x => !x.Pomin).Select(x => x.Tunel.Profil.Nazwa)];
        void Zrzut(string nazwa)
        {
            for (int i = 0; i < 5; i++) Application.DoEvents();
            JezykTesty.Sprawdz(okno, nazwa);
            if (folder == null) return;
            using var b = new Bitmap(okno.Width, okno.Height);
            okno.DrawToBitmap(b, new Rectangle(Point.Empty, okno.Size));
            b.Save(Path.Combine(folder, $"{nazwa}-{motyw}.png"));
        }
        w.Zaznaczony = t[48];
        Zrzut("dluga");
        Assert.Equal(51, Widac().Length);
        Assert.Equal(["Biuro", "Magazyn", "ZAKLAD_SERWIS_BARDZO_DLUGA_NAZWA", "KLIENT_01", "KLIENT_02"], Widac()[..5]);
        var wiersze = Wszystkie(strona).OfType<WierszTunelu>().ToHashSet();
        strona.Odswiez();
        Assert.True(wiersze.SetEquals(Wszystkie(strona).OfType<WierszTunelu>()));   // odswiezanie nie tworzy wierszy od nowa

        w.Szukane = "klient_17"; strona.ZmienionoFiltr();
        Assert.Equal(["KLIENT_17"], Widac());
        w.Szukane = "magazyn.example"; strona.ZmienionoFiltr();                       // adres serwera
        Assert.Equal(["Magazyn"], Widac());
        w.Szukane = "brak takiego"; strona.ZmienionoFiltr(); Zrzut("dluga-brak");
        Assert.Empty(Widac());
        (w.Szukane, w.Filtr) = ("", Filtr.Wlaczone); strona.ZmienionoFiltr(); Zrzut("dluga-wlaczone");
        Assert.Equal(3, Widac().Length);
        w.Filtr = Filtr.Ulubione; strona.ZmienionoFiltr();
        Assert.Equal(2, Widac().Length);
        (w.Filtr, w.ListaSzczegolowa) = (Filtr.Wszystkie, true); strona.ZmienionoFiltr(); Zrzut("dluga-szczegolowa");

        using (var d = new Dymek(w, () => { }, () => { }, () => { }) { Location = new Point(-4000, -4000) })
        {
            d.Show();
            Application.DoEvents();
            if (folder != null)
            {
                using var b = new Bitmap(d.Width, d.Height);
                d.DrawToBitmap(b, new Rectangle(Point.Empty, d.Size));
                b.Save(Path.Combine(folder, $"dluga-dymek-{motyw}.png"));
            }
        }

        foreach (TunelProces x in t) (x.Faza, x.Stan) = (Faza.Rozlaczony, null);      // pomiary celowo zostaja, jak tuz po rozlaczeniu
        w.ListaSzczegolowa = false;
        strona.ZmienionoFiltr(); strona.Odswiez(); Zrzut("dluga-rozlaczone");
        Assert.True(string.CompareOrdinal(Widac()[0], "Biuro") == 0 && Widac().Length == 51);
        KartaRuchu ruch = Wszystkie(strona).OfType<KartaRuchu>().Single();
        using var obraz = new Bitmap(ruch.Width, ruch.Height);
        ruch.DrawToBitmap(obraz, ruch.ClientRectangle);
        for (int y = 0; y < obraz.Height; y++) for (int x = 0; x < obraz.Width; x++) Assert.NotEqual(Wyglad.Linia.ToArgb(), obraz.GetPixel(x, y).ToArgb());
    }

    private static void Narysuj(string? folder, Motyw motyw, float skala)
    {
        TunelProces[] t =
        [
            Tunel(T("Biuro", "Office"), 1, true, Faza.Polaczony, 18, 882_900_992, 132_120_576, true), Tunel(T("Magazyn", "Warehouse"), 2, false, Faza.Polaczony, 95, 216_006_656, 38_797_312, true),
            Tunel(T("Pracownia bardzo długa nazwa", "Workshop with a very long name"), 3, false, Faza.Polaczony, null, 0, 9_000), Tunel(T("Sklep", "Shop"), 4, false, Faza.Polaczony, 900, 12_582_912, 6_291_456),
            Tunel(T("Serwis", "Service"), 5, false, Faza.Rozlaczony, null, 0, 0), Tunel(T("Oddział", "Branch"), 6, false, Faza.Polaczony, 40, 38_797_312, 8_388_608),
            Tunel(T("Klient", "Client"), 7, true, Faza.NieOdpowiada, 40, 38_797_312, 8_388_608), Tunel(T("Hala", "Hall"), 8, false, Faza.Blad, null, 0, 0), Tunel("Start", 9, true, Faza.Laczenie, null, 0, 0),
        ];
        t[7].Blad = T("Nie udało się znaleźć adresu serwera hala.example.com. Sprawdź internet i DNS.", "Could not find the address of the server hall.example.com. Check the internet connection and DNS.");
        t[5].Kolizja = T("10.6.0.0/24: tę samą sieć ma już tunel „Magazyn”. Nie wiadomo, którędy poszedłby ruch.", "10.6.0.0/24: the tunnel “Warehouse” already has the same network. It is unclear which way the traffic would go.");
        using var okno = new GlowneOkno(t, motyw);
        if (skala != 1) okno.UstawSkale(skala);
        okno.ShowInTaskbar = false;
        okno.StartPosition = FormStartPosition.Manual;
        okno.Location = new Point(-4000, -4000);
        okno.Show();
        var w = (IOkno)okno;
        void Zrzut(string nazwa)
        {
            for (int i = 0; i < 5; i++) Application.DoEvents();
            JezykTesty.Sprawdz(okno, nazwa);
            if (folder == null) return;
            using var b = new Bitmap(okno.Width, okno.Height);
            okno.DrawToBitmap(b, new Rectangle(Point.Empty, okno.Size));
            b.Save(Path.Combine(folder, $"{nazwa}-{motyw}.png"));
        }
        foreach (TunelProces x in t) { w.Zaznaczony = x; Zrzut("glowne-" + x.Profil.Nazwa.Split(' ')[0]); }
        w.Zaznaczony = t[0];
        okno.ClientSize = new Size(Wyglad.S(760), Wyglad.S(520));
        Zrzut("male");
        okno.ClientSize = new Size(Wyglad.S(1040), Wyglad.S(700));
        w.SzczegolyRozwiniete = true;
        okno.Edytuj(t[4]); Zrzut("edycja");
        string klucz = "PrivateKey = " + Convert.ToBase64String(new byte[32]);
        string Pokazane() => Wszystkie(okno).OfType<Pole>().Single(p => p.Wnetrze.Multiline && p.Wartosc.Contains("PrivateKey")).Wartosc;
        void Klik(string napis) { ((IButtonControl)Wszystkie(okno).OfType<Przycisk>().Single(p => p.Text == napis)).PerformClick(); Application.DoEvents(); }
        Strona Ekran() => Wszystkie(okno).OfType<Strona>().Single(s => s.Visible);
        Assert.DoesNotContain(klucz, Pokazane());
        Klik(T("Pokaż klucze", "Show keys")); Zrzut("edycja-klucze");
        Assert.Contains(klucz, Pokazane());
        Assert.False(Ekran().Zmieniona);                 // samo pokazanie to nie zmiana
        okno.UstawSkale(skala);                          // ekran budowany od nowa, np. po zmianie motywu
        Assert.Contains(klucz, Pokazane());
        Klik(T("Ukryj klucze", "Hide keys"));
        Assert.DoesNotContain(klucz, Pokazane());
        Assert.False(Ekran().Zmieniona);
        okno.Edytuj(t[0]); Zrzut("podglad");
        Assert.DoesNotContain(klucz, Pokazane());
        Klik(T("Pokaż klucze", "Show keys"));
        Assert.Contains(klucz, Pokazane());
        okno.Dodaj(); Zrzut("dodaj");
        okno.MikroTik(t[0]); Zrzut("mikrotik");
        okno.PokazUstawienia(); Zrzut("ustawienia");
        for (int i = 0; i < StronaPomocy.Rozdzialy(StronaPomocy.Wczytaj()).Count; i++) { okno.PokazDoTestu(new StronaPomocy(() => { }, _ => { }, i)); Zrzut("pomoc" + i); }
        okno.Siec("Ethernet", "192.168.10.1", "48:8F:5A:11:22:33", "");
        okno.PokazSieci(); Zrzut("sieci-puste");
        void Wpisz(string s) => Wszystkie(okno).OfType<Pole>().Single(p => p.Wnetrze.AccessibleName == T("Nazwa sieci", "Network name")).Wartosc = s;
        Wpisz(T("Firma", "Work"));
        okno.UstawSkale(skala);                          // wpisana nazwa przechodzi do nowego ekranu
        Assert.Equal(T("Firma", "Work"), Wszystkie(okno).OfType<Pole>().Single(p => p.Wnetrze.AccessibleName == T("Nazwa sieci", "Network name")).Wartosc);
        Klik(T("Zapamiętaj tę sieć", "Save this network"));
        okno.Siec("Wi-Fi", "10.0.0.1", "00:11:22:33:44:55", "Kawiarnia");
        okno.UstawSieci(t[4]);
        Wszystkie(okno).OfType<PoleWyboru>().Single(p => p.Text == T("Firma", "Work")).Checked = true;
        Assert.True(Ekran().Zmieniona);
        Zrzut("sieci-tunel");
        Klik(T("Zapisz", "Save"));
        Assert.Single(t[4].Profil.NieWSieciach);
        Assert.False(t[4].Profil.PilnujeSieci);          // bez "Lacz przy starcie" nic sie nie dzieje samo
        t[4].Profil.LaczPrzyStarcie = true;
        (t[4].ZaufanaTeraz, w.Zaznaczony) = (T("Firma", "Work"), t[4]);
        Assert.Equal(T("Zaufana sieć", "Trusted network"), Stany.Opisz(t[4]).Tekst);
        Assert.False(Stany.Problem(t[4]));
        Zrzut("sieci-w-zaufanej");
        (t[4].ZaufanaTeraz, t[4].Profil.LaczPrzyStarcie) = ("", false);
        okno.PokazSieci(); Zrzut("sieci");
        var zajeta = new SiecZajeta(IPNetwork.Parse("10.6.0.0/24"), T("Frog-Magazyn", "Frog-Warehouse"), Wlasciciel.Frog);
        okno.PokazDoTestu(new StronaKolizji(T("Oddział", "Branch"), [new Kolizja(IPNetwork.Parse("10.6.0.0/24"), zajeta)], [IPAddress.Parse("10.6.0.15")], _ => null, false));
        Zrzut("kolizja");
        var karta = new SiecZajeta(IPNetwork.Parse("192.168.1.0/24"), "Ethernet", Wlasciciel.SiecLokalna);
        var lokalna = new StronaKolizji("Klient", [new Kolizja(karta.Siec, karta)], [IPAddress.Parse("192.168.1.1")], _ => null, true);
        okno.PokazDoTestu(lokalna); Zrzut("kolizja-karta");
        Opcja[] opcje = [.. Wszystkie(lokalna).OfType<Opcja>()];
        Assert.Equal([true, false], opcje.Select(o => o.Checked));
        opcje[1].Checked = true;
        Assert.False(opcje[0].Checked);                  // jeden wybor, nie dwa
        opcje[0].Checked = true;
        ((IButtonControl)Wszystkie(lokalna).OfType<Przycisk>().Single(p => p.Text == T("Połącz", "Connect"))).PerformClick();
        Assert.Equal(Decyzja.MimoTo, lokalna.Wynik.Result!.Value.Decyzja);

        // pokrycie wybrane przez uzytkownika: informacja zamiast wykrzyknika
        (t[5].Kolizja, t[5].Pokrycie) = ("", new Kolizja(karta.Siec, karta).Informacja);
        Assert.False(Stany.Problem(t[5]));
        Assert.Equal(T("Połączony", "Connected"), Stany.Opisz(t[5]).Tekst);
        okno.PokazDoTestu(new StronaTuneli(w)); w.Zaznaczony = t[5]; Zrzut("pokrycie");
        Assert.Contains(Wszystkie(okno).OfType<Przycisk>(), p => p.Text == T("Zmień wybór", "Change choice") && p.Visible);
        okno.PokazDoTestu(new StronaPusta(w)); Zrzut("pusta");
        var import = new StronaImportu(() => [], _ => [new("biuro", "", StanImportu.Nowy, ""), new("dom-2", "", StanImportu.ZmienionaNazwa, T("Nazwa „dom” jest zajęta przez inną konfigurację.", "The name “dom” is used by another configuration.")), new("klient", "", StanImportu.Nowy, ""),
            new("serwis", "", StanImportu.JestJuz, T("Ta sama konfiguracja jest już jako „Serwis”.", "The same configuration already exists as “Service”.")), new("stary", "", StanImportu.Blad, T("Linia 3: nieznane ustawienie Jc", "Line 3: unknown setting Jc"))], _ => { }, () => { });
        okno.PokazDoTestu(import); Zrzut("import-pusty"); import.Wczytaj(["x"]); Zrzut("import");
        using (var d = new Dymek(w, () => { }, () => { }, () => { }))
        {
            d.Location = new Point(-4000, -4000);
            d.Show();
            Application.DoEvents();
            if (folder != null)
            {
                using var b = new Bitmap(d.Width, d.Height);
                d.DrawToBitmap(b, new Rectangle(Point.Empty, d.Size));
                b.Save(Path.Combine(folder, $"dymek-{motyw}.png"));
            }
        }
        if (folder == null) return;
        using var ikony = new Bitmap(400, 80);
        using (Graphics g = Graphics.FromImage(ikony))
        {
            g.Clear(motyw == Motyw.Jasny ? Color.FromArgb(0xEE, 0xEE, 0xEE) : Color.FromArgb(0x20, 0x20, 0x20));
            for (int i = 0; i < 3; i++)
            {
                int x = 8 + i * 130;
                foreach (int b in new[] { 16, 24, 48 })
                {
                    using Bitmap o = Zasobnik.Obraz(i, b);
                    g.DrawImage(o, new Rectangle(x, 16, b, b));
                    x += b + 8;
                }
            }
        }
        ikony.Save(Path.Combine(folder, $"ikony-{motyw}.png"));
    }
}
