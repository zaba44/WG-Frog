// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Drawing;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Forms;
using FrogVXLAN.Kontrolki;
using FrogVXLAN.Okna;
using FrogVXLAN.Procesy;
using FrogVXLAN.WireGuard;
using FrogVXLAN.Zabezpieczenia;
using Xunit;

namespace FrogVXLAN.Testy;

/// <summary>Podmienia folder i konto Windows, wiec nie moze isc rownolegle z innymi testami, ktore zakladaja sejf.</summary>
[Collection("sejf")]
public sealed class SejfTesty : IDisposable
{
    private const int Malo = 1000;   // iteracje; prawdziwa liczba tylko spowalnialaby testy
    private const string Haslo = "cztery przypadkowe słowa";
    private readonly string _folder = Directory.CreateTempSubdirectory("wgfrog").FullName;
    private readonly string _dotad = Magazyn.Folder;
    private readonly Func<byte[], byte[]> _otworz = Sejf.OtworzKoperteKonta;

    public SejfTesty() => Magazyn.Folder = _folder;

    public void Dispose()
    {
        (Magazyn.Folder, Sejf.OtworzKoperteKonta) = (_dotad, _otworz);
        Directory.Delete(_folder, true);
    }

    private static string Klucz(int i) => Convert.ToBase64String([.. Enumerable.Repeat((byte)i, 32)]);
    private static string Conf(int i) => $"[Interface]\r\nPrivateKey = {Klucz(i)}\r\nAddress = 10.9.{i}.2/32\r\n\r\n[Peer]\r\nPublicKey = {Klucz(200)}\r\nAllowedIPs = 10.9.{i}.0/24\r\nEndpoint = a.example.com:51820\r\n";

    private static Magazyn ZTunelami(int ile)
    {
        var m = new Magazyn { Tunele = [.. Enumerable.Range(1, ile).Select(i => new Profil { Nazwa = $"Klient {i}", Tekst = Conf(i), Ulubiony = i == 3 })] };
        m.Tunele[0].Vxlan = new Konfiguracja { Vtep = "10.9.1.1", Vni = 47 };
        m.Zapisz();
        return m;
    }

    private static Magazyn Wczytaj() => Magazyn.Wczytaj(_ => { });
    private static void InnyKomputer() => Sejf.OtworzKoperteKonta = _ => throw new CryptographicException("inne konto");
    private static void MaWszystkie(Magazyn m, int ile) => Assert.Equal(Enumerable.Range(1, ile).Select(Conf), m.Tunele.Select(p => p.Tekst));

    [Fact]
    public void Podmieniona_koperta_hasla_nie_odblokuje_programu()
    {
        ZTunelami(1).Przeszyfruj(Sejf.Nowy(Haslo, new Zasady(), false, Malo));
        Sejf obcy = Sejf.Nowy("haslo wlamywacza", new Zasady(), false, Malo), s = Wczytaj().Sejf!;
        (s.Sol, s.PodHaslem) = (obcy.Sol, obcy.PodHaslem);
        Assert.False(s.OtworzHaslem("haslo wlamywacza"));
    }

    [Fact]
    public void Nieudany_eksport_zostawia_poprzednia_kopie()
    {
        string plik = Path.Combine(_folder, "kopia.wgfrog");
        ZapisPliku.Calosc(plik, [1]);
        using (File.Open(plik, FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.ThrowsAny<Exception>(() => ZapisPliku.Calosc(plik, [2]));
        Assert.Equal([1], File.ReadAllBytes(plik));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(plik)!, "*.tmp"));
    }

    [Fact]
    public void Haslo_nic_nie_zmienia_na_tym_samym_koncie()
    {
        Magazyn m = ZTunelami(51);
        m.Przeszyfruj(Sejf.Nowy(Haslo, new Zasady(), false, Malo));
        Assert.False(File.Exists(Magazyn.Nowy));                 // wersja 0.4 nie znajdzie tuneli, wiec ich nie zniszczy
        Assert.True(File.Exists(Magazyn.SprzedHasla));
        Assert.DoesNotContain(Klucz(1), File.ReadAllText(Magazyn.PlikSejfu));
        Magazyn w = Wczytaj();
        Assert.True(w.Sejf!.Otwarty);
        Assert.False(w.Sejf.Zasady.Cokolwiek);
        MaWszystkie(w, 51);
        Assert.Equal(47u, w.Tunele[0].Vxlan!.Vni);
        Assert.True(w.Tunele[2].Ulubiony);
    }

    [Fact]
    public void Na_innym_komputerze_wystarcza_haslo_i_tylko_raz()
    {
        Magazyn m = ZTunelami(5);
        m.Przeszyfruj(Sejf.Nowy(Haslo, new Zasady { Chronione = [false, true, false, false, false] }, false, Malo));
        InnyKomputer();
        Magazyn w = Wczytaj();
        Assert.True(w.Sejf!.Obcy);
        Assert.Throws<SejfZamkniety>(() => w.Tunele[0].Tekst);
        Assert.True(w.Sejf.Zasady.Chroni(Czynnosc.Okno));        // zanim sejf sie otworzy, chronione jest wszystko
        w.Tunele[0].Ulubiony = true;
        w.Zapisz();                                              // zapis przy zamknietym sejfie niczego nie moze zgubic
        w = Wczytaj();
        Assert.False(w.Sejf!.OtworzHaslem("zle haslo"));
        Assert.True(w.Sejf.OtworzHaslem(Haslo));
        MaWszystkie(w, 5);
        Assert.False(w.Sejf.Zasady.Chroni(Czynnosc.Okno));
        w.Zapisz();
        Sejf.OtworzKoperteKonta = _otworz;
        MaWszystkie(Wczytaj(), 5);                               // nowa koperta, wiec juz bez pytania
    }

    [Fact]
    public void Szyfrowanie_samym_haslem_nie_zostawia_koperty_konta()
    {
        Magazyn m = ZTunelami(3);
        m.Przeszyfruj(Sejf.Nowy(Haslo, new Zasady(), false, Malo));
        m.Sejf!.UstawHasloPoStarcie(true);
        m.Zapisz();
        Assert.DoesNotContain("podKontem", File.ReadAllText(Magazyn.PlikSejfu));
        Magazyn w = Wczytaj();
        Assert.False(w.Sejf!.Otwarty);
        Assert.False(w.Sejf.Obcy);
        Assert.Throws<SejfZamkniety>(() => w.Tunele[0].Tekst);
        Assert.Throws<SejfZamkniety>(() => w.Tunele[0].Tekst = "x");
        Assert.True(w.Sejf.OtworzHaslem(Haslo));
        w.Zapisz();
        Assert.True(w.Sejf.HasloPoStarcie);                      // samo podanie hasla nie oslabia ochrony
        MaWszystkie(w, 3);
    }

    [Fact]
    public void Zmiana_hasla_i_wylaczenie()
    {
        Magazyn m = ZTunelami(4);
        m.Przeszyfruj(Sejf.Nowy(Haslo, new Zasady(), false, Malo));
        m.Przeszyfruj(Sejf.Nowy("zupełnie inne", m.Sejf!.Zasady, false, Malo));
        Assert.False(Wczytaj().Sejf!.OtworzHaslem(Haslo));
        Assert.True(Wczytaj().Sejf!.OtworzHaslem("zupełnie inne"));
        MaWszystkie(m, 4);
        m.Przeszyfruj(null);
        Assert.False(File.Exists(Magazyn.PlikSejfu));
        Magazyn w = Wczytaj();
        Assert.Null(w.Sejf);
        MaWszystkie(w, 4);
    }

    [Fact]
    public void Jeden_nieczytelny_tunel_przerywa_calosc_i_niczego_nie_psuje()
    {
        Magazyn m = ZTunelami(3);
        m.Tunele[1].Zaszyfrowane = Convert.ToBase64String(new byte[80]);
        m.Zapisz();
        string przed = File.ReadAllText(Magazyn.Nowy);
        Assert.Contains("Klient 2", Assert.Throws<CryptographicException>(() => m.Przeszyfruj(Sejf.Nowy(Haslo, new Zasady(), false, Malo))).Message);
        Assert.Equal(przed, File.ReadAllText(Magazyn.Nowy));
        Assert.False(File.Exists(Magazyn.PlikSejfu));
        Assert.Null(m.Sejf);
        Assert.Equal(Conf(1), m.Tunele[0].Tekst);
    }

    [Fact]
    public void Nieudane_wylaczenie_zostawia_sejf()
    {
        Magazyn m = ZTunelami(3);
        m.Przeszyfruj(Sejf.Nowy(Haslo, new Zasady(), false, Malo));
        Sejf s = m.Sejf!;
        using (new FileStream(Magazyn.PlikSejfu, FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.ThrowsAny<Exception>(() => m.Przeszyfruj(null));   // pliku nie da sie usunac
        Assert.Same(s, m.Sejf);
        MaWszystkie(m, 3);
        MaWszystkie(Wczytaj(), 3);
        Assert.NotNull(Wczytaj().Sejf);
        Assert.False(File.Exists(Magazyn.Nowy));
    }

    [Fact]
    public void Nieudany_zapis_cofa_zmiane()
    {
        Magazyn m = ZTunelami(3);
        Directory.CreateDirectory(Magazyn.PlikSejfu);   // zapis pliku sie nie uda
        Assert.ThrowsAny<Exception>(() => m.Przeszyfruj(Sejf.Nowy(Haslo, new Zasady(), false, Malo)));
        Assert.Null(m.Sejf);
        MaWszystkie(m, 3);
        MaWszystkie(Wczytaj(), 3);
    }

    [Fact]
    public void Licznik_prob_przetrwa_ponowne_uruchomienie()
    {
        Magazyn m = ZTunelami(1);
        m.Przeszyfruj(Sejf.Nowy(Haslo, new Zasady(), false, Malo));
        m.Sejf!.UstawPin("1234");
        m.Zapisz();
        Assert.DoesNotContain("1234", File.ReadAllText(Magazyn.PlikSejfu));
        for (int i = 0; i < 3; i++) Assert.Equal(WynikPinu.Zly, m.Sejf.SprawdzPin("0000", () => { m.Zapisz(); return true; }));
        m = Wczytaj();
        Assert.Equal(2, m.Sejf!.ZostaloProb);
        Assert.Equal(WynikPinu.Zly, m.Sejf.SprawdzPin("0000", () => { m.Zapisz(); return true; }));
        Assert.Equal(WynikPinu.Wyczerpany, m.Sejf.SprawdzPin("0000", () => { m.Zapisz(); return true; }));
        m = Wczytaj();
        Assert.Equal(WynikPinu.Wyczerpany, m.Sejf!.SprawdzPin("1234", () => { m.Zapisz(); return true; }));   // dobry PIN juz nie pomaga
        Assert.True(m.Sejf.OtworzHaslem(Haslo));
        Assert.Equal(WynikPinu.Dobry, m.Sejf.SprawdzPin("1234", () => { m.Zapisz(); return true; }));
        Assert.Equal(5, m.Sejf.ZostaloProb);
        Assert.Equal(WynikPinu.BezZapisu, m.Sejf.SprawdzPin("1234", () => false));   // bez zapisu licznika PIN nie jest sprawdzany
        Assert.Equal(5, m.Sejf.ZostaloProb);
    }

    [Fact]
    public void Podmiana_zasad_albo_tunelu_w_pliku_nic_nie_daje()
    {
        Magazyn m = ZTunelami(2);
        m.Przeszyfruj(Sejf.Nowy(Haslo, new Zasady { Chronione = [false, true, false, false, false] }, false, Malo));
        JsonNode j = JsonNode.Parse(File.ReadAllText(Magazyn.PlikSejfu))!;
        byte[] z = Convert.FromBase64String((string)j["sejf"]!["zasady"]!);
        z[^1] ^= 1;
        j["sejf"]!["zasady"] = Convert.ToBase64String(z);
        j["tunele"]![1]!["wireguard"] = (string)j["tunele"]![0]!["wireguard"]!;
        File.WriteAllText(Magazyn.PlikSejfu, j.ToJsonString());
        Magazyn w = Wczytaj();
        Assert.True(w.Sejf!.Zasady.Chroni(Czynnosc.Okno));       // uszkodzone zasady = chronione wszystko
        Assert.False(w.Sejf.PinDziala);
        Assert.Equal(Conf(1), w.Tunele[0].Tekst);
        Assert.ThrowsAny<CryptographicException>(() => w.Tunele[1].Tekst);
        j.AsObject().Remove("sejf");
        File.WriteAllText(Magazyn.PlikSejfu, j.ToJsonString());
        Assert.ThrowsAny<CryptographicException>(() => Wczytaj().Tunele[0].Tekst);
    }

    [Theory]
    [InlineData("123", false)]
    [InlineData("1234", true)]
    [InlineData("12345678", true)]
    [InlineData("123456789", false)]
    [InlineData("12a4", false)]
    [InlineData("١٢٣٤", false)]
    public void Pin_ma_4_do_8_cyfr(string pin, bool dobry) => Assert.Equal(dobry, Sejf.SprawdzNowyPin(pin) == null);

    [Fact]
    public void Znacznik_klucza_dziala_tylko_w_linii_klucza()
    {
        string tekst = UkrywanieKluczy.Ukryj($"# PrivateKey = {Klucz(9)}\r\n" + Conf(1), out List<string> klucze);
        Assert.DoesNotContain(Klucz(1), tekst);
        Assert.DoesNotContain(Klucz(9), tekst);                  // stary klucz w komentarzu to nadal klucz
        Assert.DoesNotContain(Klucz(1), UkrywanieKluczy.Ukryj(Conf(1).Replace("PrivateKey", "\u00A0PrivateKey\u2003"), out _));   // parser przyjmuje takie odstepy
        string podstep = tekst.Replace("Address = ", "DNS = (zapisany klucz 2)\r\n# (zapisany klucz 2)\r\nAddress = ");
        string wynik = UkrywanieKluczy.Przywroc(podstep, klucze);
        Assert.Contains("PrivateKey = " + Klucz(1), wynik);
        Assert.Equal(1, wynik.Split(Klucz(1)).Length - 1);
        Assert.Equal($"# PrivateKey = {Klucz(9)}\r\n" + Conf(1), UkrywanieKluczy.Przywroc(tekst, klucze));
    }

    [Fact]
    public void Kopia_z_haslem_wraca_z_vxlanem()
    {
        Magazyn m = ZTunelami(3);
        m.Tunele.Add(new Profil { Nazwa = "Sam VXLAN", Vxlan = new Konfiguracja { Vtep = "10.1.1.1" } });
        string plik = Path.Combine(_folder, "k" + Kopia.Rozszerzenie);
        Kopia.Zapisz(plik, m.Tunele, Haslo, Malo);
        Assert.DoesNotContain("Klient", File.ReadAllText(plik));
        Assert.Null(Kopia.Otworz(plik).Odszyfruj("zle"));
        var t = ImportTuneli.Czytaj([plik], [("klient 2", Conf(9)), ("Trzeci", Conf(3))], k => k.Odszyfruj(Haslo));
        Assert.Equal([StanImportu.Nowy, StanImportu.ZmienionaNazwa, StanImportu.JestJuz, StanImportu.Nowy], t.Select(x => x.Stan));
        Assert.Equal((47u, Conf(1)), (t[0].Kopia!.Vxlan!.Vni, t[0].Tekst));
        Assert.Empty(ImportTuneli.Czytaj([plik], [], _ => null));
        m.Tunele.Add(new Profil { Nazwa = "Klient 1 bez VXLAN", Tekst = Conf(1) });
        Kopia.Zapisz(plik, m.Tunele, Haslo, Malo);
        Assert.All(ImportTuneli.Czytaj([plik], [], k => k.Odszyfruj(Haslo)), x => Assert.Equal(StanImportu.Nowy, x.Stan));
        File.WriteAllText(plik, """{"format":"WG-Frog kopia","wersja":1,"iteracje":10,"sol":null,"dane":null}""");
        Assert.Null(Kopia.Otworz(plik).Odszyfruj(Haslo));
        File.WriteAllText(plik, "{}");
        Assert.Equal(StanImportu.Blad, ImportTuneli.Czytaj([plik], [], _ => []).Single().Stan);
    }

    [Theory]
    [InlineData("Dom Łódź", "Dom-Lodz")]
    [InlineData("Żółć @ biuro", "Zolc---biuro")]
    [InlineData("nul", "tunel-nul")]
    [InlineData("COM1.x", "tunel-COM1.x")]
    [InlineData("日本", "tunel")]
    [InlineData("wg_0=+.-a", "wg_0=+.-a")]
    public void Nazwa_pliku_conf(string nazwa, string plik) => Assert.Equal(plik, Kopia.NazwaPliku(nazwa));

    [Fact]
    public void Zip_wczyta_aplikacja_wireguard()
    {
        Profil[] t = [new() { Nazwa = "Dom Łódź", Tekst = Conf(1) }, new() { Nazwa = "dom-lodz", Tekst = Conf(2).Replace("\r\n", "\n") }, new() { Nazwa = new string('ż', 32), Tekst = Conf(3) }];
        string plik = Path.Combine(_folder, "e.zip");
        Kopia.ZapiszZip(plik, t);
        using (ZipArchive z = ZipFile.OpenRead(plik))
        {
            Assert.Equal(["Dom-Lodz.conf", "dom-lodz-2.conf", new string('z', 32) + ".conf"], z.Entries.Select(e => e.FullName));
            Assert.All(z.Entries, e => Assert.Matches(@"^[a-zA-Z0-9_=+.-]{1,32}\.conf$", e.FullName));
            using Stream s = z.Entries[1].Open();
            var b = new byte[10];
            s.ReadExactly(b);
            Assert.Equal("[Interface", Encoding.ASCII.GetString(b));   // bez znacznika BOM
        }
        Assert.All(ImportTuneli.Czytaj([plik], []), x => Assert.Equal(StanImportu.Nowy, x.Stan));
    }

    // Okno

    private static IEnumerable<Control> Wszystkie(Control c) => c.Controls.Cast<Control>().SelectMany(d => Wszystkie(d).Prepend(d));

    private static void NaWatkuOkna(Action co)
    {
        Exception? blad = null;
        var w = new Thread(() => { try { co(); } catch (Exception e) { blad = e; } });
        w.SetApartmentState(ApartmentState.STA);
        w.Start();
        w.Join();
        if (blad != null) throw new InvalidOperationException(blad.ToString());
    }

    [Fact]
    public void Klucze_z_klawiatury_omijaja_historie_schowka() => NaWatkuOkna(() =>
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern nint SendMessageW(nint okno, uint co, nint w, nint l);
        List<DataObject> schowek = [];
        Action<DataObject> dotad = Wyglad.DoSchowka;
        Wyglad.DoSchowka = schowek.Add;
        try
        {
            using var okno = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) };
            var pole = new Pole(Conf(1), 5) { Tajne = true };
            okno.Controls.Add(pole);
            okno.Show();
            pole.Wnetrze.Select(0, 0);
            SendMessageW(pole.Wnetrze.Handle, 0x301, 0, 0);
            Assert.Empty(schowek);                                         // nic nie zaznaczono
            pole.Wnetrze.Select(0, 11);
            SendMessageW(pole.Wnetrze.Handle, 0x102, 3, 0);                // Ctrl+C z klawiatury
            SendMessageW(pole.Wnetrze.Handle, 0x301, 0, 0);                // menu
            Assert.Equal(Conf(1), pole.Wartosc);
            SendMessageW(pole.Wnetrze.Handle, 0x102, 24, 0);               // Ctrl+X
            Assert.Equal(Conf(1)[11..], pole.Wartosc);
            pole.Wnetrze.Undo();
            Assert.Equal(Conf(1), pole.Wartosc);
            Assert.Equal(3, schowek.Count);
            foreach (DataObject d in schowek)
            {
                Assert.Equal("[Interface]", d.GetText());
                Assert.All(new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" }, f => Assert.True(d.GetDataPresent(f)));
            }
            Wyglad.DoSchowka = _ => throw new System.Runtime.InteropServices.ExternalException();
            pole.Wnetrze.Select(0, 11);
            SendMessageW(pole.Wnetrze.Handle, 0x300, 0, 0);                // schowek zajety: tekst zostaje
            Assert.Equal(Conf(1), pole.Wartosc);
        }
        finally { Wyglad.DoSchowka = dotad; }
    });

    [Fact]
    public void Wyjatki_i_blokada() => NaWatkuOkna(() =>
    {
        TunelProces[] t = [.. Enumerable.Range(1, 3).Select(i => new TunelProces(new Profil { Nazwa = "T" + i, Tekst = Conf(i) }, _ => { }))];
        var z = new Zasady { Chronione = [false, false, false, true, false], Wyjatki = { [t[1].Profil.Id] = Wyjatek.NiePytaj, [t[2].Profil.Id] = Wyjatek.ZawszePytaj } };
        using var okno = new GlowneOkno(t, Motyw.Jasny, Sejf.Nowy(Haslo, z, false, Malo)) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) };
        okno.Show();
        bool L(int i) => okno.TrzebaPytac(Czynnosc.Laczenie, t[i]);
        Assert.Equal((true, false, true), (L(0), L(1), L(2)));
        Assert.False(okno.TrzebaPytac(Czynnosc.Rozlaczanie, t[0]));
        Assert.True(okno.TrzebaPytac(Czynnosc.Rozlaczanie, t));              // w grupie jest tunel "zawsze pytaj"
        Assert.False(okno.TrzebaPytac(Czynnosc.Klucze));
        okno.Odblokowano();
        Assert.Equal((false, false, true), (L(0), L(1), L(2)));
        Assert.False(okno.Zablokowane);

        // odsloniete klucze znikaja przy blokadzie, a zaczety formularz czeka pod nia
        z.Chronione[(int)Czynnosc.Okno] = true;
        okno.Edytuj(t[0]);
        Przycisk P(string n) => Wszystkie(okno).OfType<Przycisk>().Single(p => p.Text == n);
        Pole tekst = Wszystkie(okno).OfType<Pole>().Single(p => p.Wartosc.Contains("PrivateKey"));
        P("Pokaż klucze").PerformClick();
        Assert.Contains(Klucz(1), tekst.Wartosc);
        tekst.Wartosc += "# dopisane";
        okno.Zablokuj();
        Application.DoEvents();
        Assert.True(okno.Zablokowane);
        Assert.DoesNotContain(Klucz(1), tekst.Wartosc);
        Assert.Single(Wszystkie(okno).OfType<Strona>(), s => s.Visible);
        Assert.Single(Wszystkie(okno).OfType<StronaBlokady>());
        okno.UstawSkale(1.25f);                                              // zmiana skali buduje okno od nowa
        Application.DoEvents();
        Assert.Single(Wszystkie(okno).OfType<StronaBlokady>(), s => s.Visible);
        Pole haslo = Wszystkie(Wszystkie(okno).OfType<StronaBlokady>().Single()).OfType<Pole>().Single();
        haslo.Wartosc = "zle";
        P("Odblokuj").PerformClick();
        Assert.True(okno.Zablokowane);
        haslo.Wartosc = Haslo;
        P("Odblokuj").PerformClick();
        Application.DoEvents();
        Assert.False(okno.Zablokowane);
        Assert.Contains("# dopisane", Wszystkie(okno).OfType<Pole>().Single(p => p.Wartosc.Contains("PrivateKey")).Wartosc);
        Array.Clear(z.Chronione);                                            // samo haslo, nic nie zaznaczone
        z.Wyjatki.Clear();
        okno.Odblokowano();
        okno.PokazDoTestu(new StronaZabezpieczen(okno));
        okno.Zablokuj();
        Application.DoEvents();
        Assert.Empty(Wszystkie(okno).OfType<StronaZabezpieczen>());
        Assert.False(okno.Zablokowane);
        Wyglad.Skala = 1;
    });

    [Fact]
    public void Uszkodzony_plik_schodzi_z_drogi()
    {
        ZTunelami(2).Przeszyfruj(Sejf.Nowy(Haslo, new Zasady(), false, Malo));
        File.WriteAllText(Magazyn.PlikSejfu, "{ uszkodzone");
        Assert.Empty(Wczytaj().Tunele);
        Assert.Single(Directory.GetFiles(_folder, "*.uszkodzony"));
        ZTunelami(3);
        MaWszystkie(Wczytaj(), 3);
    }

    [Fact]
    public void Ekrany_zabezpieczen_sie_rysuja() => NaWatkuOkna(() =>
    {
        string? folder = Environment.GetEnvironmentVariable("WGFROG_ZRZUTY");
        float skala = float.TryParse(Environment.GetEnvironmentVariable("WGFROG_SKALA"), out float sk) ? sk / 100 : 1;
        foreach (Motyw m in new[] { Motyw.Jasny, Motyw.Ciemny })
        {
            void Zapisz(Control c, string nazwa)
            {
                for (int i = 0; i < 5; i++) Application.DoEvents();
                JezykTesty.Sprawdz(c, nazwa);
                using var b = new Bitmap(c.Width, c.Height);
                c.DrawToBitmap(b, new Rectangle(Point.Empty, c.Size));
                if (folder != null) b.Save(Path.Combine(folder, $"{nazwa}-{m}.png"));
            }
            void Pokaz(Form f, string nazwa)
            {
                using (f)
                {
                    (f.StartPosition, f.Location, f.ShowInTaskbar) = (FormStartPosition.Manual, new Point(-4000, -4000), false);
                    f.Show();
                    Zapisz(f, nazwa);
                }
            }
            TunelProces[] t = [.. Enumerable.Range(1, 23).Select(i => new TunelProces(new Profil { Nazwa = "Klient " + i, Tekst = Conf(i) }, _ => { }))];
            foreach (bool jest in new[] { false, true })
            {
                var z = new Zasady { Chronione = [true, true, false, false, false] };
                Sejf? s = jest ? Sejf.Nowy(Haslo, z, false, Malo) : null;
                if (s != null) s.UstawPin("1234");
                using var okno = new GlowneOkno(t, m, s) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) };
                okno.UstawSkale(skala);
                okno.Show();
                if (s != null)
                {
                    Zapisz(okno, "blokada");
                    using (var d = new Dymek(okno, () => { }, () => { }, () => { })) Pokaz(d, "blokada-dymek");
                    okno.Odblokowano();
                }
                Zapisz(okno, "lista-sejf" + jest);
                okno.PokazDoTestu(new StronaZabezpieczen(okno)); Zapisz(okno, "zabezpieczenia" + jest);
                okno.Eksportuj(); Zapisz(okno, "eksport" + jest);
                if (s == null) continue;
                okno.Edytuj(t[0]); Zapisz(okno, "edycja-sejf");
                Pokaz(new OknoOdblokowania(s, () => true, T("Połączenie „Klient 1”", "Connecting “Client 1”"), false), "okno-pin");
                Pokaz(new OknoSekretu(T("Hasło główne", "Master password"), T("Opis, który zajmuje więcej niż jedną linijkę, żeby sprawdzić zawijanie tekstu w małym oknie.", "A description longer than one line, to check wrapping in a small window."), T("Hasło", "Password"), true, T("Ustaw hasło", "Set password"), _ => null), "okno-haslo");
                using var menu = new MenuTunelu(okno);
                Assert.True(menu.Wypelnij(t[0]));
                Assert.Equal(6, menu.Items.OfType<ToolStripMenuItem>().Count());
                menu.Show(new Point(-3000, -3000));
                Zapisz(menu, "menu");
            }
        }
        Wyglad.Skala = 1;
    });
}
