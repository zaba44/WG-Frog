// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using FrogVXLAN.Procesy;
using FrogVXLAN.Usluga;
using Xunit;

namespace FrogVXLAN.Testy;

public sealed class UslugaTesty : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("wgfrog").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    private DateTime _start = DateTime.UtcNow;
    private static readonly string Klucz = Convert.ToBase64String(new byte[32]);
    private static WpisUslugi Wpis(string nazwa, int nr) => new()
    {
        Id = new Guid(nr, 0, 0, new byte[8]), Nazwa = nazwa,
        Tekst = $"[Interface]\r\nPrivateKey = {Klucz}\r\nAddress = 10.8.{nr}.2/32\r\n[Peer]\r\nPublicKey = {Klucz}\r\nAllowedIPs = 10.8.{nr}.0/24\r\nEndpoint = 127.0.0.1:9\r\n",
    };

    /// <summary>Laczenie udaje samo ustawienie fazy, wiec nie powstaja prawdziwe karty.</summary>
    private PracaUslugi Praca(List<string> polaczone, Func<Profil, Zlecenie>? plan = null) => new(_folder)
    {
        Planuj = (p, _, _) => plan?.Invoke(p) ?? new Zlecenie { Nazwa = p.Nazwa, Trasy = ["10.8.0.0/24"] },
        StartWindows = () => _start,
        Laczenie = (t, z) => { polaczone.Add(t.Profil.Nazwa); (t.Ostatnie, t.Faza) = (z, Faza.Polaczony); return Task.CompletedTask; },
    };

    private static void Czekaj(Func<bool> co) => Assert.True(SpinWait.SpinUntil(co, 5000));

    [Fact]
    public void Laczy_po_starcie_a_reczne_rozlaczenie_trwa_do_nastepnego()
    {
        List<string> polaczone = [];
        PracaUslugi a = Praca(polaczone);
        a.Wczytaj();
        a.Wykonaj(new Rozkaz { Co = Rozkaz.Ustaw, Wpis = Wpis("biuro", 1) });
        a.Tyknij();
        Thread.Sleep(50);
        Assert.Empty(polaczone);                                                  // samo oddanie usludze jeszcze nie laczy
        Assert.DoesNotContain("biuro", Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(_folder, "tunele.dat"))));

        _start += TimeSpan.FromHours(1);
        PracaUslugi b = Praca(polaczone);                                         // "restart Windows"
        b.Wczytaj();
        b.Tyknij();
        Czekaj(() => polaczone.Count == 1);
        StanWUsludze s = b.Wykonaj(new Rozkaz { Co = Rozkaz.Stan }).Tunele.Single();
        Assert.Equal((Faza.Polaczony, Wpis("biuro", 1).Skrot()), (s.Faza, s.Skrot));

        Assert.Equal(Faza.Rozlaczony, b.Wykonaj(new Rozkaz { Co = Rozkaz.Rozlacz, Id = s.Id }).Tunele.Single().Faza);
        b.ZmianaSieci();
        Thread.Sleep(50);
        b.Tyknij();
        Thread.Sleep(50);
        Assert.Single(polaczone);
        PracaUslugi c = Praca(polaczone);                                         // sama usluga od nowa, np. po aktualizacji
        c.Wczytaj();
        c.Tyknij();
        Thread.Sleep(50);
        Assert.Single(polaczone);
        c.Wylogowanie();
        Thread.Sleep(2100);
        c.Tyknij();
        Czekaj(() => polaczone.Count == 2);
    }

    [Fact]
    public void Nierozstrzygnieta_kolizja_czeka_na_uzytkownika()
    {
        List<string> polaczone = [];
        Praca(polaczone).Wykonaj(new Rozkaz { Co = Rozkaz.Ustaw, Wpis = Wpis("biuro", 1), Sila = true });
        PracaUslugi p = Praca(polaczone, _ => throw new NierozstrzygnietaKolizja("10.8.1.0/24: zajęta."));
        p.Wczytaj();
        p.Tyknij();
        Czekaj(() => p.Wykonaj(new Rozkaz { Co = Rozkaz.Stan }).Tunele[0].Faza == Faza.Blad);
        Assert.Contains("zajęta", p.Wykonaj(new Rozkaz { Co = Rozkaz.Stan }).Tunele[0].Blad);
        // Okno podaje wybor, ale konfiguracja zostaje ta z uslugi.
        var obce = new Zlecenie { Nazwa = "podstawiona", WireGuard = "inna", Trasy = ["10.8.1.7/32"] };
        Odpowiedz o = p.Wykonaj(new Rozkaz { Co = Rozkaz.Polacz, Id = Wpis("", 1).Id, Zlecenie = obce });
        Assert.Equal((Faza.Polaczony, "10.8.1.7/32"), (o.Tunele[0].Faza, o.Tunele[0].Trasy.Single()));
        Assert.Equal(("biuro", Wpis("biuro", 1).Tekst), (obce.Nazwa, obce.WireGuard));
    }

    [Fact]
    public void Zmienia_i_usuwa_tunele()
    {
        PracaUslugi p = Praca([]);
        p.Wykonaj(new Rozkaz { Co = Rozkaz.Ustaw, Wpis = Wpis("a", 1) });
        p.Wykonaj(new Rozkaz { Co = Rozkaz.Ustaw, Wpis = Wpis("b", 2) });
        Assert.Throws<InvalidOperationException>(() => p.Wykonaj(new Rozkaz { Co = Rozkaz.Ustaw, Wpis = Wpis("A", 3) }));        // karta nazywa sie jak tunel
        Assert.Throws<InvalidOperationException>(() => p.Wykonaj(new Rozkaz { Co = Rozkaz.Ustaw, Wpis = new WpisUslugi { Nazwa = "x", Tekst = "bzdura" } }));
        p.Wykonaj(new Rozkaz { Co = Rozkaz.Ustaw, Wpis = Wpis("nowa", 1) });
        p.Wykonaj(new Rozkaz { Co = Rozkaz.Usun, Id = Wpis("", 2).Id });
        PracaUslugi n = Praca([]);
        n.Wczytaj();
        Assert.Equal(["nowa"], n.Wykonaj(new Rozkaz { Co = Rozkaz.Stan }).Tunele.Select(t => t.Nazwa));
    }

    [Fact]
    public void Nieudany_zapis_niczego_nie_zmienia()
    {
        PracaUslugi p = Praca([]);
        p.Wykonaj(new Rozkaz { Co = Rozkaz.Ustaw, Wpis = Wpis("a", 1) });
        using var blokada = new FileStream(Path.Combine(_folder, "tunele.dat"), FileMode.Open, FileAccess.Read, FileShare.Read);
        for (int i = 0; i < 2; i++) Assert.ThrowsAny<Exception>(() => p.Wykonaj(new Rozkaz { Co = Rozkaz.Ustaw, Wpis = Wpis("b", 1) }));   // ponowienie nie moze udawac sukcesu
        Assert.ThrowsAny<Exception>(() => p.Wykonaj(new Rozkaz { Co = Rozkaz.Usun, Id = Wpis("", 1).Id }));
        Assert.Equal("a", p.Wykonaj(new Rozkaz { Co = Rozkaz.Stan }).Tunele.Single().Nazwa);
    }

    [Fact]
    public void Nieudane_usuniecie_nie_zatrzymuje_tunelu_na_stale()
    {
        List<string> polaczone = [];
        PracaUslugi p = Praca(polaczone);
        p.Wykonaj(new Rozkaz { Co = Rozkaz.Ustaw, Wpis = Wpis("a", 1), Sila = true });
        using var blokada = new FileStream(Path.Combine(_folder, "tunele.dat"), FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.ThrowsAny<Exception>(() => p.Wykonaj(new Rozkaz { Co = Rozkaz.Usun, Id = Wpis("", 1).Id }));
        p.Tyknij();
        Czekaj(() => polaczone.Count == 1);
    }

    [Fact]
    public void Nieczytelny_plik_nie_kasuje_tuneli()
    {
        string plik = Path.Combine(_folder, "tunele.dat");
        Praca([]).Wykonaj(new Rozkaz { Co = Rozkaz.Ustaw, Wpis = Wpis("a", 1) });
        byte[] dobry = File.ReadAllBytes(plik);
        PracaUslugi p = Praca([]);
        p.PrzerwaOdczytu = 1;
        using (File.Open(plik, FileMode.Open, FileAccess.Read, FileShare.None))    // np. antywirus przy starcie Windows
        {
            p.Wczytaj();
            Assert.ThrowsAny<Exception>(() => p.Wykonaj(new Rozkaz { Co = Rozkaz.Stan }));   // pusta lista kazalaby oknu usunac usluge
        }
        p.Wylogowanie();
        Assert.Equal(dobry, File.ReadAllBytes(plik));
        p.Wczytaj();
        Assert.Equal("a", p.Wykonaj(new Rozkaz { Co = Rozkaz.Stan }).Tunele.Single().Nazwa);

        File.WriteAllText(plik, "zepsuty");
        PracaUslugi n = Praca([]);
        n.PrzerwaOdczytu = 1;
        n.Wczytaj();
        Assert.Empty(n.Wykonaj(new Rozkaz { Co = Rozkaz.Stan }).Tunele);
        Assert.Equal("zepsuty", File.ReadAllText(Directory.GetFiles(_folder, "*.uszkodzony").Single()));
    }

    [Fact]
    public void Nastepny_tunel_czeka_az_poprzedni_zalozy_trasy()
    {
        List<TunelProces> polaczone = [];
        var p = new PracaUslugi(_folder)
        {
            Planuj = (x, _, _) => new Zlecenie { Nazwa = x.Nazwa }, StartWindows = () => _start,
            Laczenie = (t, _) => { t.Faza = Faza.Laczenie; polaczone.Add(t); return Task.CompletedTask; },
        };
        for (int i = 1; i < 3; i++) p.Wykonaj(new Rozkaz { Co = Rozkaz.Ustaw, Wpis = Wpis("t" + i, i), Sila = true });
        p.Tyknij();
        Czekaj(() => polaczone.Count == 1);
        Thread.Sleep(600);
        Assert.Single(polaczone);
        polaczone[0].Faza = Faza.Polaczony;
        Czekaj(() => polaczone.Count == 2);
    }

    [Fact]
    public async Task Milczacy_klient_nie_wylacza_kanalu()
    {
        string nazwa = "wgfrog-test-" + Guid.NewGuid().ToString("N");
        using var koniec = new CancellationTokenSource();
        int przedtem = UslugaWindows.CzasKlienta;
        UslugaWindows.CzasKlienta = 700;
        try
        {
            Task serwer = UslugaWindows.Obsluguj(() => new NamedPipeServerStream(nazwa, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous), Praca([]), false, koniec.Token);
            using (var milczy = new NamedPipeClientStream(".", nazwa, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                await milczy.ConnectAsync(5000);
                await Task.Delay(1500);
            }
            using var k = new NamedPipeClientStream(".", nazwa, PipeDirection.InOut, PipeOptions.Asynchronous);
            await k.ConnectAsync(5000);
            await k.WriteAsync(Encoding.UTF8.GetBytes("""{"Co":"stan"}""" + "\n"));
            Assert.NotNull(await new StreamReader(k, Encoding.UTF8).ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
            koniec.Cancel();
            await serwer.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { UslugaWindows.CzasKlienta = przedtem; }
    }

    [Fact]
    public async Task Kanal_przenosi_polecenia_i_bledy()
    {
        PracaUslugi p = Praca([]);
        string nazwa = "wgfrog-test-" + Guid.NewGuid().ToString("N");
        async Task<Odpowiedz> Przez(string linia)
        {
            using var s = new NamedPipeServerStream(nazwa, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            Task serwer = Task.Run(async () => { await s.WaitForConnectionAsync(); await UslugaWindows.Odpowiedz(s, p); });
            using var k = new NamedPipeClientStream(".", nazwa, PipeDirection.InOut, PipeOptions.Asynchronous);
            await k.ConnectAsync(5000);
            await k.WriteAsync(Encoding.UTF8.GetBytes(linia + "\n"));
            string odp = (await new StreamReader(k, Encoding.UTF8).ReadLineAsync())!;
            await serwer;
            return JsonSerializer.Deserialize(odp, JsonUslugi.Default.Odpowiedz)!;
        }
        WpisUslugi duzy = Wpis("łódź", 1);
        duzy.Tekst += "# " + new string('x', 20_000) + "\r\n";                     // wiecej niz jeden odczyt
        Assert.Null((await Przez(JsonSerializer.Serialize(new Rozkaz { Co = Rozkaz.Ustaw, Wpis = duzy }, JsonUslugi.Default.Rozkaz))).Blad);
        Assert.Equal("łódź", (await Przez("""{"Co":"stan"}""")).Tunele.Single().Nazwa);
        Assert.Contains("nie zna polecenia", (await Przez("""{"Co":"nowosc"}""")).Blad);
        Assert.NotNull((await Przez("to nie json")).Blad);
    }

    [Fact]
    public void Dostep_maja_tylko_system_i_administratorzy()
    {
        string[] wolno = ["S-1-5-18", "S-1-5-32-544"];
        DirectorySecurity f = InstalatorUslugi.TylkoSystem();
        Assert.True(f.AreAccessRulesProtected);
        Assert.Equal(wolno, f.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Where(r => r.AccessControlType == AccessControlType.Allow).Select(r => r.IdentityReference.Value).Order());
        var k = UslugaWindows.Uprawnienia().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();
        Assert.Equal(wolno, k.Where(r => r.AccessControlType == AccessControlType.Allow).Select(r => r.IdentityReference.Value).Order());
        Assert.Equal("S-1-5-2", k.Single(r => r.AccessControlType == AccessControlType.Deny).IdentityReference.Value);   // dostep przez siec
        Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), InstalatorUslugi.Plik);
    }

    [Fact]
    public async Task Tunel_w_oknie_pokazuje_stan_uslugi()
    {
        List<string> polecenia = [];
        var usluga = new KlientUslugi { Zamiast = r => { polecenia.Add(r.Co); return r.Co == Rozkaz.Polacz && polecenia.Count > 2 ? throw new InvalidOperationException("odmowa") : Task.FromResult(new Odpowiedz()); } };
        var t = new TunelProces(Wpis("biuro", 1).NaProfil(), _ => { }) { Usluga = usluga };
        long przed = Environment.TickCount64;
        await Task.Delay(40);
        await t.Polacz(new Zlecenie());
        Assert.Equal(Faza.Laczenie, t.Faza);
        t.Przyjmij(new StanWUsludze { Faza = Faza.Rozlaczony }, przed);             // odpowiedz sprzed polecenia
        Assert.Equal(Faza.Laczenie, t.Faza);
        await Task.Delay(40);
        t.Przyjmij(new StanWUsludze { Faza = Faza.Polaczony, OdUtc = DateTime.UtcNow, Stan = new StanTunelu { Uzgodnienie = 3 }, Trasy = ["10.8.1.0/24"] }, Environment.TickCount64);
        Assert.Equal(Widok.Polaczony, t.Widok);
        Assert.Equal("10.8.1.0/24", t.Ostatnie!.Trasy.Single());
        await t.Rozlacz(false);
        Assert.Equal(Faza.Rozlaczony, t.Faza);
        await t.Polacz(new Zlecenie());
        Assert.Equal((Faza.Blad, "odmowa"), (t.Faza, t.Blad));
        Assert.Equal([Rozkaz.Polacz, Rozkaz.Rozlacz, Rozkaz.Polacz], polecenia);
    }

    [Fact]
    public void Nieudana_aktualizacja_przywraca_poprzednie_pliki()
    {
        string f = Path.Combine(Path.GetTempPath(), "wgfrog-" + Guid.NewGuid().ToString("N")), nowe = Path.Combine(f, "nowe"), stare = Path.Combine(f, "stare");
        string Exe(string w) => Path.Combine(w, "a.exe");
        string Dll(string w) => Path.Combine(w, "sterownik", "b.dll");
        void Zapisz(string w, string tresc)
        {
            Directory.CreateDirectory(Path.Combine(w, "sterownik"));
            File.WriteAllText(Exe(w), tresc);
            File.WriteAllText(Dll(w), tresc);
        }
        try
        {
            Zapisz(f, "1");
            Zapisz(nowe, "2");
            using (File.Open(Dll(f), FileMode.Open, FileAccess.Read, FileShare.Read))   // antywirus trzyma jeden plik
                Assert.ThrowsAny<Exception>(() => InstalatorUslugi.Podmien(nowe, stare));
            InstalatorUslugi.Przywroc(stare);
            Assert.Equal(("1", "1"), (File.ReadAllText(Exe(f)), File.ReadAllText(Dll(f))));
            Zapisz(nowe, "3");
            InstalatorUslugi.Podmien(nowe, stare);
            Assert.Equal(("3", "3"), (File.ReadAllText(Exe(f)), File.ReadAllText(Dll(f))));
            InstalatorUslugi.Przywroc(stare);
            Assert.Equal(("1", "1"), (File.ReadAllText(Exe(f)), File.ReadAllText(Dll(f))));
            Assert.False(Directory.Exists(stare) || Directory.Exists(nowe));
        }
        finally { Directory.Delete(f, true); }
    }

    [Fact]
    public void Cofniecie_usuwa_pliki_dodane_przez_nowa_wersje()
    {
        string f = Directory.CreateTempSubdirectory("wgfrog").FullName, nowe = Path.Combine(f, "nowe"), stare = Path.Combine(f, "stare");
        void Plik(string tresc, params string[] p)
        {
            string plik = Path.Combine([f, .. p]);
            Directory.CreateDirectory(Path.GetDirectoryName(plik)!);
            File.WriteAllText(plik, tresc);
        }
        string[] Sa() => [.. Directory.GetFiles(f, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(f, p) + "=" + File.ReadAllText(p)).Order()];
        try
        {
            Plik("1", "a.exe");
            Plik("klucze", "dane", "tunele.dat");
            string[] przed = Sa();
            void Nowe() { Plik("2", "nowe", "a.exe"); Plik("2", "nowe", "b.dll"); Plik("2", "nowe", "x", "y", "łódź.dll"); }
            Nowe();
            InstalatorUslugi.Podmien(nowe, stare);
            Assert.True(File.Exists(Path.Combine(f, "x", "y", "łódź.dll")));
            InstalatorUslugi.Przywroc(stare);
            Assert.Equal(przed, Sa());
            Assert.False(Directory.Exists(Path.Combine(f, "x")));

            Nowe();
            using (File.Open(Path.Combine(nowe, "x", "y", "łódź.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))   // blad w polowie podmiany
                Assert.ThrowsAny<Exception>(() => InstalatorUslugi.Podmien(nowe, stare));
            InstalatorUslugi.Przywroc(stare);
            Directory.Delete(nowe, true);
            Assert.Equal(przed, Sa());
        }
        finally { Directory.Delete(f, true); }
    }

    [Fact]
    public void Do_uslugi_trafiaja_tylko_oryginalne_biblioteki()
    {
        string f = Directory.CreateTempSubdirectory("wgfrog").FullName, zrodlo = Path.Combine(f, "z"), cel = Path.Combine(f, "c");
        string sterownik = Path.Combine(AppContext.BaseDirectory, "sterownik", "wireguard");
        try
        {
            Oryginal.KopiujBiblioteki(sterownik, zrodlo);   // zgodnosc sum z plikami w projekcie
            Assert.Equal(Oryginal.Biblioteki.Keys.Order(), Directory.GetFiles(zrodlo, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(zrodlo, p)).Order());
            string obcy = Path.Combine(zrodlo, "amd64", "version.dll");
            File.WriteAllText(obcy, "obcy");
            Oryginal.KopiujBiblioteki(zrodlo, cel);
            Assert.False(File.Exists(Path.Combine(cel, "amd64", "version.dll")));
            using (FileStream p = File.OpenWrite(Path.Combine(zrodlo, "arm64", "wireguard.dll"))) p.WriteByte(0);
            Assert.Contains("wireguard.dll", Assert.Throws<InvalidOperationException>(() => Oryginal.KopiujBiblioteki(zrodlo, cel)).Message);
        }
        finally { Directory.Delete(f, true); }
    }

    [Fact]
    public void Podlozony_plik_o_nazwie_uruchomionego_jest_rozpoznany()
    {
        string f = Directory.CreateTempSubdirectory("wgfrog").FullName, a = Path.Combine(f, "a.dll"), b = Path.Combine(f, "b.dll");
        string wzor = Path.Combine(Environment.SystemDirectory, "version.dll");
        File.Copy(wzor, a);
        nint modul = System.Runtime.InteropServices.NativeLibrary.Load(a);
        bool Ten(string plik) { using FileStream p = new(plik, FileMode.Open, FileAccess.Read, FileShare.Read); return Oryginal.ToObraz(p.SafeFileHandle, modul); }
        try
        {
            Assert.True(Ten(a));
            File.Move(a, b);      // wczytanego pliku nie da sie nadpisac, ale mozna go przemianowac
            File.Copy(wzor, a);
            Assert.False(Ten(a));
            Assert.True(Ten(b));
            string kopia = Path.Combine(f, "kopia.exe");
            Oryginal.KopiujProgram(Environment.ProcessPath!, kopia);
            Assert.Equal(File.ReadAllBytes(Environment.ProcessPath!), File.ReadAllBytes(kopia));
            Assert.Throws<InvalidOperationException>(() => Oryginal.KopiujProgram(a, kopia));
            using (Oryginal.Zablokuj(b))
            {
                Assert.Throws<IOException>(() => File.Move(b, b + "2"));
                Assert.True(Ten(b));
            }
        }
        finally
        {
            System.Runtime.InteropServices.NativeLibrary.Free(modul);
            Directory.Delete(f, true);
        }
    }
}
