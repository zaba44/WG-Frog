// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net;
using System.Reflection;
using FrogVXLAN.Kontrolki;
using FrogVXLAN.Siec;
using FrogVXLAN.WireGuard;
using FrogVXLAN.Zabezpieczenia;
using static FrogVXLAN.Kontrolki.Wyglad;

namespace FrogVXLAN.Okna;

/// <summary>Dodawanie i zmiana tunelu: konfiguracja WireGuard oraz VXLAN jako dodatek.</summary>
internal sealed class StronaTunelu : Strona
{
    private readonly Profil _profil;
    private readonly bool _nowy;
    private readonly Func<string, bool> _zajeta;
    private readonly Action<Profil> _zapisano;
    private readonly Action _wroc;
    private readonly Zgody _zgody;
    private readonly Opcja[] _wyjatek;
    private readonly Przycisk _pokaz;
    private List<string> _klucze = [];
    private bool _jawne;
    private readonly Pole _nazwa, _tekst, _vtep, _vni, _port, _mtu, _most, _interfejs;
    private readonly PoleWyboru _start, _wlaczVxlan, _tylko;
    private string _poczatek;

    /// <param name="zajeta">Czy nazwe ma juz inny tunel.</param>
    public StronaTunelu(Profil? stary, Func<string, bool> zajeta, Zgody zgody, Action<Profil> zapisano, Action wroc)
    {
        _nowy = stary == null;
        (_profil, _zajeta, _zgody, _zapisano, _wroc) = (stary ?? new Profil(), zajeta, zgody, zapisano, wroc);
        Konfiguracja v = _profil.Vxlan ?? new Konfiguracja();
        _nazwa = new Pole(_profil.Nazwa);
        _nazwa.Wnetrze.MaxLength = 32;
        _start = new PoleWyboru(T("Łącz przy starcie programu", "Connect when the program starts"), _profil.LaczPrzyStarcie);
        _tekst = new Pole(_profil.MaWireGuard ? UkrywanieKluczy.Ukryj(_profil.Tekst, out _klucze) : "", 10, podpowiedz: "[Interface]\nPrivateKey = …\nAddress = …\n\n[Peer]\n…") { Tajne = true };
        _pokaz = new Przycisk(T("Pokaż klucze", "Show keys"), () => PokazKlucze(!_jawne));
        _pokaz.Visible = _profil.MaWireGuard;
        _wlaczVxlan = new PoleWyboru(T("Dołącz VXLAN", "Add VXLAN"), _profil.Vxlan != null);
        _vtep = new Pole(v.Vtep);
        _vni = new Pole(v.Vni.ToString());
        _port = new Pole(v.Port.ToString());
        _mtu = new Pole(v.Mtu.ToString());
        _most = new Pole(_profil.Most);
        _interfejs = new Pole(_profil.InterfejsWg);
        _tylko = new PoleWyboru(T("Przez WireGuard przesyłaj tylko VXLAN, pomiń pozostałe AllowedIPs", "Send only VXLAN through WireGuard, skip other AllowedIPs"), _profil.TylkoVxlan);

        var vxlan = new Karta(new Kolumny(Podpisane(T("Adres routera w tunelu", "Router address in the tunnel"), _vtep), Podpisane("VNI", _vni), Podpisane(T("Port UDP", "UDP port"), _port),
            Podpisane(T("MTU karty (0 = dobierz)", "Adapter MTU (0 = automatic)"), _mtu), Podpisane(T("Most na MikroTiku", "Bridge on MikroTik"), _most), Podpisane(T("WireGuard na MikroTiku", "WireGuard on MikroTik"), _interfejs)), _tylko);
        _wlaczVxlan.CheckedChanged += (_, _) =>
        {
            vxlan.Pomijaj(!_wlaczVxlan.Checked);
            ZgadnijRouter();
        };
        _tekst.Wnetrze.Leave += (_, _) => ZgadnijRouter();
        vxlan.Pomijaj(!_wlaczVxlan.Checked);

        _wyjatek = [.. new[] { T("jak w ustawieniach", "as in settings"), T("zawsze pytaj", "always ask"), T("nie pytaj", "do not ask") }.Select((n, i) => new Opcja(n, i == (int)(zgody.Wyjatek ?? 0)))];
        var wyjatek = new Rzad([new Napis(T("PIN przy łączeniu i rozłączaniu:", "PIN for connecting and disconnecting:"), 14, 0, Opis), .. _wyjatek]) { Odstep = 16 };
        wyjatek.Pomijaj(zgody.Wyjatek == null);

        Arkusz(_nowy ? T("Dodaj tunel", "Add tunnel") : T("Zmień tunel", "Edit tunnel"), wroc,
            new Kolumny(Podpisane(T("Nazwa", "Name"), _nazwa), new Stos(_start) { Padding = new Padding(0, 0, 0, S(7)) }), wyjatek,
            new Rzad(new Napis(T("Konfiguracja WireGuard", "WireGuard configuration"), 14, 1), new Rozpychacz(), _pokaz, new Przycisk(T("Wczytaj z pliku…", "Load from file…"), ZPliku)),
            _tekst, new Napis(T("Puste pole oznacza sam VXLAN, bez szyfrowania.", "An empty field means VXLAN only, without encryption."), 12, 0, Opis), _wlaczVxlan, vxlan,
            new Rzad(new Rozpychacz(), new Przycisk(T("Anuluj", "Cancel"), wroc), new Przycisk(T("Zapisz", "Save"), Zapisz, Rodzaj.Glowny)));
        _poczatek = Stan;
    }

    private string Stan => string.Join('\u0001', _nazwa.Wartosc, Tekst, _vtep.Wartosc, _vni.Wartosc, _port.Wartosc, _mtu.Wartosc, _most.Wartosc, _interfejs.Wartosc,
        _start.Checked, _wlaczVxlan.Checked, _tylko.Checked, Wyjatek);

    private Wyjatek Wyjatek => (Wyjatek)Math.Max(0, Array.FindIndex(_wyjatek, o => o.Checked));

    public override bool Zmieniona => Stan != _poczatek;

    public override Strona Odtworz()
    {
        var s = new StronaTunelu(_nowy ? null : _profil, _zajeta, _zgody, _zapisano, _wroc) { _poczatek = _poczatek };
        foreach (var (z, do_) in new[] { (_nazwa, s._nazwa), (_tekst, s._tekst), (_vtep, s._vtep), (_vni, s._vni), (_port, s._port), (_mtu, s._mtu), (_most, s._most), (_interfejs, s._interfejs) })
            do_.Wartosc = z.Wartosc;
        (s._klucze, s._jawne) = (_klucze, _jawne);
        s._pokaz.Ustaw(_jawne ? T("Ukryj klucze", "Hide keys") : T("Pokaż klucze", "Show keys"));
        s._pokaz.Visible = _klucze.Count > 0 || _jawne;
        s._wyjatek[(int)Wyjatek].Checked = true;
        (s._start.Checked, s._wlaczVxlan.Checked, s._tylko.Checked) = (_start.Checked, _wlaczVxlan.Checked, _tylko.Checked);
        return s;
    }

    private string Tekst => UkrywanieKluczy.Przywroc(_tekst.Wartosc, _klucze);

    /// <summary>Zawsze, bo klucz mogl zostac wklejony albo wczytany z pliku bez "Pokaż klucze".</summary>
    public override void Zablokowano()
    {
        PokazKlucze(false);
        _pokaz.Visible = _klucze.Count > 0;
    }

    private void PokazKlucze(bool jawne)
    {
        if (jawne && !_zgody.Klucze()) return;
        string t = Tekst;
        _jawne = jawne;
        _tekst.Wartosc = jawne ? t : UkrywanieKluczy.Ukryj(t, out _klucze);
        _pokaz.Ustaw(jawne ? T("Ukryj klucze", "Hide keys") : T("Pokaż klucze", "Show keys"));
    }

    private void ZgadnijRouter()
    {
        if (!_wlaczVxlan.Checked || _vtep.Wartosc.Length > 0) return;
        try { _vtep.Wartosc = Profil.ZgadnijVtep(KonfiguracjaWg.Parsuj(Tekst)); }
        catch (FormatException) { /* konfiguracji jeszcze nie ma, blad pokaze zapis */ }
    }

    private void ZPliku()
    {
        using var d = new OpenFileDialog { Filter = T("Konfiguracja WireGuard (*.conf)|*.conf|Wszystkie pliki|*.*", "WireGuard configuration (*.conf)|*.conf|All files|*.*") };
        if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
        try { _tekst.Wartosc = File.ReadAllText(d.FileName).ReplaceLineEndings("\r\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Pytanie.Ostrzez(this, e.Message); return; }
        if (_nazwa.Wartosc.Length == 0) _nazwa.Wartosc = Path.GetFileNameWithoutExtension(d.FileName);
        ZgadnijRouter();
    }

    private void Zapisz()
    {
        string nazwa = _nazwa.Wartosc.Trim(), tekst = Tekst;
        Konfiguracja? v = null;
        if (_wlaczVxlan.Checked)
        {
            if (!uint.TryParse(_vni.Wartosc, out uint vni)) vni = 0;   // zero odrzuci kontrola ponizej, z wlasciwym komunikatem
            if (!int.TryParse(_port.Wartosc, out int port)) port = 0;
            if (!int.TryParse(_mtu.Wartosc, out int mtu)) mtu = -1;
            v = new() { Vtep = _vtep.Wartosc.Trim(), Vni = vni, Port = port, Mtu = mtu };
        }
        if (_zajeta(nazwa)) { Pytanie.Ostrzez(this, T("Tunel o tej nazwie już jest.", "A tunnel with this name already exists.")); return; }
        if (Profil.Sprawdz(nazwa, tekst, v) is { } blad) { Pytanie.Ostrzez(this, blad); return; }
        if (!_zgody.Zmiany() || !_zgody.ZmienWyjatek(_profil.Id, Wyjatek) || _start.Checked && !_profil.LaczPrzyStarcie && !_zgody.Autostart(_profil.Id)) return;
        try { _profil.Tekst = tekst; }
        catch (System.Security.Cryptography.CryptographicException e) { Pytanie.Ostrzez(this, T("Windows nie zaszyfrował klucza: ", "Windows could not encrypt the key: ") + e.Message); return; }
        _profil.Nazwa = nazwa;
        _profil.Vxlan = v;
        _profil.TylkoVxlan = _tylko.Checked;
        _profil.Most = _most.Wartosc.Trim();
        _profil.InterfejsWg = _interfejs.Wartosc.Trim();
        _profil.LaczPrzyStarcie = _start.Checked;
        _zapisano(_profil);
    }
}

/// <summary>Konfiguracja wlaczonego tunelu. Zmienic jej wtedy nie mozna, ale obejrzec i skopiowac tak.</summary>
internal sealed class StronaPodgladu : Strona
{
    private readonly (string Nazwa, string Tekst, Zgody Zgody, Action Wroc) _d;
    private readonly Pole _pole;
    private readonly Przycisk _pokaz;
    private bool _jawne;

    public StronaPodgladu(string nazwa, string tekst, Zgody zgody, Action wroc)
    {
        _d = (nazwa, tekst, zgody, wroc);
        _pole = new Pole("", 16, tylkoOdczyt: true) { Tajne = true };
        _pole.Wnetrze.AccessibleName = T("Konfiguracja WireGuard", "WireGuard configuration");
        _pokaz = new Przycisk(T("Pokaż klucze", "Show keys"), () => { if (_jawne || _d.Zgody.Klucze()) Pokaz(!_jawne); });
        Przycisk? kopiuj = null;
        kopiuj = new Przycisk(T("Kopiuj", "Copy"), () =>
        {
            try { KopiujTajne(_pole.Wartosc); kopiuj!.Ustaw(T("Skopiowano", "Copied")); }
            catch (System.Runtime.InteropServices.ExternalException) { _pole.Wnetrze.SelectAll(); _pole.Wnetrze.Focus(); }   // schowek zajety przez inny program
        }, Rodzaj.Zwykly, Ikona.Kopiuj);
        Arkusz(T("Konfiguracja · ", "Configuration · ") + nazwa, wroc, new Rzad(new Napis(T("Tunel jest włączony. Żeby coś zmienić, najpierw go rozłącz.", "The tunnel is on. Disconnect it first to make changes."), 14, 0, Opis), new Rozpychacz(), _pokaz, kopiuj), _pole);
        Pokaz(false);
    }

    public override void Zablokowano() => Pokaz(false);

    private void Pokaz(bool jawne)
    {
        _jawne = jawne;
        _pole.Wartosc = jawne ? _d.Tekst.ReplaceLineEndings("\r\n") : UkrywanieKluczy.Ukryj(_d.Tekst, out _);
        _pokaz.Ustaw(jawne ? T("Ukryj klucze", "Hide keys") : T("Pokaż klucze", "Show keys"));
    }

    public override Strona Odtworz()
    {
        var s = new StronaPodgladu(_d.Nazwa, _d.Tekst, _d.Zgody, _d.Wroc);
        s.Pokaz(_jawne);
        return s;
    }
}

internal enum Decyzja { RozlaczInne, TylkoAdresy, MimoTo }

/// <summary>Sieci nowego tunelu nachodza na cos, co juz dziala. Pyta, co z tym zrobic.</summary>
internal sealed class StronaKolizji : Strona
{
    private readonly (string Nazwa, List<Kolizja> Kolizje, List<IPAddress> Propozycje, Func<List<IPAddress>, string?> Sprawdz, bool Cala) _dane;
    private readonly TaskCompletionSource<(Decyzja, List<IPAddress>)?> _wynik;
    private readonly Opcja _rozlacz, _adresy, _mimo;
    private readonly Pole _lista;

    /// <summary>Null = uzytkownik zrezygnowal.</summary>
    public Task<(Decyzja Decyzja, List<IPAddress> Adresy)?> Wynik => _wynik.Task;

    /// <param name="sprawdz">Zwraca opis bledu dla wpisanych adresow albo null.</param>
    /// <param name="cala">Zaznacz na poczatku cala siec przez tunel.</param>
    public StronaKolizji(string nazwa, List<Kolizja> kolizje, List<IPAddress> propozycje, Func<List<IPAddress>, string?> sprawdz, bool cala)
        : this((nazwa, kolizje, propozycje, sprawdz, cala), new(TaskCreationOptions.RunContinuationsAsynchronously)) { }

    private StronaKolizji((string Nazwa, List<Kolizja> Kolizje, List<IPAddress> Propozycje, Func<List<IPAddress>, string?> Sprawdz, bool Cala) dane, TaskCompletionSource<(Decyzja, List<IPAddress>)?> wynik)
    {
        (_dane, _wynik) = (dane, wynik);
        string[] inne = [.. dane.Kolizje.Select(k => k.Zajeta.Karta).Distinct().Select(Kolizje.BezPrzedrostka)];
        bool dasie = dane.Kolizje.All(k => k.DaSieRozlaczyc), lokalne = dane.Kolizje.All(k => k.ZSieciaLokalna);
        _adresy = new Opcja(lokalne ? T("Przez tunel kieruj tylko te adresy (/32):", "Send only these addresses (/32) through the tunnel:") : T($"Zostaw oba. Przez „{dane.Nazwa}” kieruj tylko te adresy (/32):", $"Keep both. Send only these addresses (/32) through “{dane.Nazwa}”:"), !dane.Cala);   // rozlaczenie dzialajacego tunelu tylko po swiadomym wyborze
        _rozlacz = new Opcja(dasie ? T($"Rozłącz {string.Join(", ", inne.Select(i => $"„{i}”"))} i połącz „{dane.Nazwa}”", $"Disconnect {string.Join(", ", inne.Select(i => $"“{i}”"))} and connect “{dane.Nazwa}”") : T("Rozłącz drugą stronę (niemożliwe, to nie tylko tunele WireGuard)", "Disconnect the other side (not possible, it is not only WireGuard tunnels)")) { Enabled = dasie };
        _mimo = new Opcja(lokalne ? T("Całą sieć przez tunel, jak w aplikacji WireGuard", "The whole network through the tunnel, as in the WireGuard app") : T("Połącz mimo to", "Connect anyway"), dane.Cala);
        _lista = new Pole(string.Join("\r\n", dane.Propozycje), 4);
        _lista.Wnetrze.AccessibleName = T("Adresy, po jednym w wierszu", "Addresses, one per line");
        _lista.Wnetrze.Enter += (_, _) => _adresy.Checked = true;
        static Napis O(string t) => new(t, 12, 0, Opis);
        // Opcje musza lezec bezposrednio w jednym panelu: w osobnych Windows uznalby je za osobne wybory.
        Control[] wybor = lokalne
            ? [_mimo, O(T("Urządzenia o tych adresach podłączone lokalnie mogą być niedostępne, dopóki tunel działa. Program zapamięta ten wybór i następnym razem nie zapyta.", "Local devices with these addresses may be unreachable while the tunnel is on. The program remembers this choice and will not ask next time.")),
                _adresy, _lista, O(T("Jeden adres w wierszu. Reszta tej sieci zostaje na karcie sieciowej.", "One address per line. The rest of this network stays on the network adapter."))]
            : [_adresy, _lista, O(T("Jeden adres w wierszu. Ten wybór nie rozłącza niczego.", "One address per line. This choice does not disconnect anything.")), _rozlacz, _mimo];
        Arkusz(T("Sieci się pokrywają", "Networks overlap"), Rezygnuj, [new Napis(string.Join("\n\n", dane.Kolizje.Select(k => k.Opis)), 14, 0, Opis), .. wybor,
            new Rzad(new Rozpychacz(), new Przycisk(T("Anuluj", "Cancel"), Rezygnuj), new Przycisk(T("Połącz", "Connect"), Zatwierdz, Rodzaj.Glowny))]);
    }

    public override Strona Odtworz()
    {
        var s = new StronaKolizji(_dane, _wynik);
        s._lista.Wartosc = _lista.Wartosc;
        (s._adresy.Checked, s._rozlacz.Checked, s._mimo.Checked) = (_adresy.Checked, _rozlacz.Checked, _mimo.Checked);
        return s;
    }

    private void Rezygnuj() => _wynik.TrySetResult(null);
    public override void Porzucona() => Rezygnuj();

    private void Zatwierdz()
    {
        if (!_adresy.Checked) { _wynik.TrySetResult((_rozlacz.Checked ? Decyzja.RozlaczInne : Decyzja.MimoTo, [])); return; }
        var lista = new List<IPAddress>();
        string? blad = null;
        foreach (string s in _lista.Wartosc.Split(['\r', '\n', ',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            string a = s.EndsWith("/32") ? s[..^3] : s;
            if (IPAddress.TryParse(a, out IPAddress? ip) && ip.ToString().Equals(a, StringComparison.OrdinalIgnoreCase)) lista.Add(ip);
            else { blad = T($"„{s}” nie jest adresem IP.", $"“{s}” is not an IP address."); break; }
        }
        if (blad == null && lista.Count == 0) blad = T("Wpisz co najmniej jeden adres.", "Enter at least one address.");
        if ((blad ?? _dane.Sprawdz(lista)) is { } b) Pytanie.Ostrzez(this, b);
        else _wynik.TrySetResult((Decyzja.TylkoAdresy, lista));
    }
}

/// <summary>Gotowe polecenia do wklejenia w terminalu MikroTika oraz polecenia, ktore je cofaja.</summary>
internal sealed class StronaMikroTik : Strona
{
    private readonly (string Nazwa, string Most, string Dodaj, string Cofnij, Action Wroc) _d;

    public StronaMikroTik(string nazwa, string most, string dodaj, string cofnij, Action wroc)
    {
        _d = (nazwa, most, dodaj, cofnij, wroc);
        Arkusz("MikroTik · " + nazwa, wroc, [
            new Napis(T($"Wklej w terminalu routera. VXLAN trafi do mostu „{most}”, sprawdź najpierw tę nazwę. Klient WireGuard musi już być na routerze.", $"Paste into the router's terminal. VXLAN will join the bridge “{most}”, so check that name first. The WireGuard client must already exist on the router."), 14, 0, Opis),
            .. Czesc(T("Włączenie VXLAN-u", "Turning VXLAN on"), dodaj, 12), .. Czesc(T("Cofnięcie tych zmian", "Undoing these changes"), cofnij, 5)]);
    }

    public override Strona Odtworz() => new StronaMikroTik(_d.Nazwa, _d.Most, _d.Dodaj, _d.Cofnij, _d.Wroc);

    private static Control[] Czesc(string tytul, string tekst, int linie)
    {
        var pole = new Pole(tekst.TrimEnd(), linie, tylkoOdczyt: true);
        Przycisk? kopiuj = null;
        kopiuj = new Przycisk(T("Kopiuj", "Copy"), () =>
        {
            try { Clipboard.SetText(tekst); kopiuj!.Ustaw(T("Skopiowano", "Copied")); }
            catch (System.Runtime.InteropServices.ExternalException) { pole.Wnetrze.SelectAll(); pole.Wnetrze.Focus(); }   // schowek zajety przez inny program
        }, Rodzaj.Zwykly, Ikona.Kopiuj);
        return [new Rzad(new Napis(tytul, 15, 2), new Rozpychacz(), kopiuj), pole];
    }
}

internal sealed class StronaUstawien : Strona
{
    /// <summary>Co ustawienia moga zlecic oknu.</summary>
    internal interface IUstawienia
    {
        Ustawienia Ustawienia { get; }
        bool StartZWindows { get; }
        bool JestKarta { get; }
        bool KartaZajeta { get; }
        bool Zajety { get; }
        TunelProcesInfo? Wybrany { get; }
        List<string> TuneleAplikacji { get; }
        void UstawStartZWindows(bool wlacz);
        void ZmienionoUstawienia(bool motyw);
        void ZmienKarte(bool zaloz);
        void ZabijWybrany();
        void ZabijWszystkie();
        void ZatrzymajAplikacji(string nazwa);
        void PokazZabezpieczenia();
        void PokazSieci();
        bool JestUsluga { get; }
        string OpisUslugi { get; }
        void UsunUsluge();
        void Wroc();
    }

    /// <summary>Przelacznik miedzy czesciami ustawien.</summary>
    internal static Control Zakladki(int ktora, Action ogolne, Action sieci, Action zabezpieczenia) =>
        new Rzad(new Przycisk(T("Ogólne", "General"), ogolne, Rodzaj.Filtr) { Wybrany = ktora == 0 }, new Przycisk(T("Zaufane sieci", "Trusted networks"), sieci, Rodzaj.Filtr) { Wybrany = ktora == 1 },
            new Przycisk(T("Zabezpieczenia", "Security"), zabezpieczenia, Rodzaj.Filtr) { Wybrany = ktora == 2 }) { Odstep = 6 };

    internal sealed record TunelProcesInfo(string Nazwa, bool Aktywny);

    private readonly IUstawienia _okno;
    private readonly PoleWyboru _zWindows;
    private readonly Napis _karta, _wybranyBrak, _usluga;
    private readonly Przycisk _zmienKarte, _zabijWybrany, _usunUsluge;
    private readonly Stos _aplikacja = new() { Odstep = 8 };
    private string _tuneleAplikacji = "?";
    private bool _odswiezanie;
    private int _tyk;

    public StronaUstawien(IUstawienia okno)
    {
        _okno = okno;
        Ustawienia u = okno.Ustawienia;
        _zWindows = new PoleWyboru(T("Uruchamiaj po zalogowaniu do Windows", "Start after signing in to Windows"), okno.StartZWindows);
        _zWindows.CheckedChanged += (_, _) => { if (!_odswiezanie) okno.UstawStartZWindows(_zWindows.Checked); };
        PoleWyboru P(string tekst, bool jest, Action<bool> ustaw)
        {
            var p = new PoleWyboru(tekst, jest);
            p.CheckedChanged += (_, _) => { ustaw(p.Checked); okno.ZmienionoUstawienia(false); };
            return p;
        }
        Opcja M(string tekst, Motyw m)
        {
            var o = new Opcja(tekst, u.Motyw == m);
            // BeginInvoke, bo zmiana motywu buduje ten ekran od nowa, a jestesmy w srodku obslugi jego kontrolki
            o.CheckedChanged += (_, _) => { if (o.Checked) BeginInvoke(() => { u.Motyw = m; okno.ZmienionoUstawienia(true); }); };
            return o;
        }
        Opcja J(string tekst, JezykProgramu j)
        {
            var o = new Opcja(tekst, u.Jezyk == j);
            o.CheckedChanged += (_, _) => { if (o.Checked) BeginInvoke(() => { Jezyk.Ustaw(u.Jezyk = j); okno.ZmienionoUstawienia(true); }); };
            return o;
        }
        _karta = new Napis("", 14, 1);
        _zmienKarte = new Przycisk(T("Załóż kartę", "Create adapter"), () => okno.ZmienKarte(!okno.JestKarta));
        _zabijWybrany = new Przycisk(T("Zakończ wybrany siłą", "Kill selected"), okno.ZabijWybrany);
        _wybranyBrak = new Napis("", 12, 0, Opis);
        _usluga = new Napis("", 13, 0, Opis);
        _usunUsluge = new Przycisk(T("Usuń usługę…", "Remove service…"), okno.UsunUsluge);
        Assembly a = Assembly.GetExecutingAssembly();
        Arkusz(T("Ustawienia", "Settings"), okno.Wroc, Zakladki(0, () => { }, okno.PokazSieci, okno.PokazZabezpieczenia),
            new Napis(T("Uruchamianie i powiadomienia", "Startup and notifications"), 15, 2),
            new Stos(_zWindows, P(T("Po starcie z Windows pokaż tylko ikonę przy zegarze", "When started with Windows, show only the tray icon"), u.StartSchowany, x => u.StartSchowany = x),
                P(T("Krzyżyk chowa okno do ikony przy zegarze", "The X button hides the window to the tray"), u.KrzyzykChowa, x => u.KrzyzykChowa = x),
                P(T("Powiadom o zerwaniu połączenia", "Notify when a connection is lost"), u.PowiadomZerwanie, x => u.PowiadomZerwanie = x),
                P(T("Powiadom o powrocie połączenia", "Notify when a connection is restored"), u.PowiadomPowrot, x => u.PowiadomPowrot = x)) { Odstep = 8 },
            new Napis(T("Które tunele mają się wtedy łączyć, zaznaczasz przy tunelu: „Łącz przy starcie”.", "Choose which tunnels connect then with “Connect at startup” on each tunnel."), 13, 0, Opis),
            new Napis(T("Usługa: tunele przed zalogowaniem", "Service: tunnels before sign-in"), 15, 2), _usluga, new Rzad(_usunUsluge),
            new Napis(T("Wygląd", "Appearance"), 15, 2), new Rzad(M(T("Jak Windows", "Same as Windows"), Motyw.JakWindows), M(T("Jasny", "Light"), Motyw.Jasny), M(T("Ciemny", "Dark"), Motyw.Ciemny)) { Odstep = 20 },
            new Napis(T("Język", "Language"), 15, 2), new Rzad(J(T("Jak Windows", "Same as Windows"), JezykProgramu.JakWindows), J("Polski", JezykProgramu.Polski), J("English", JezykProgramu.Angielski)) { Odstep = 20 },
            new Napis(T("Karta VXLAN", "VXLAN adapter"), 15, 2), new Rzad(_karta, new Rozpychacz(), _zmienKarte),
            new Napis(T("Karta jest jedna, więc VXLAN działa w jednym tunelu naraz. Sam WireGuard jej nie potrzebuje.", "There is only one adapter, so VXLAN works in one tunnel at a time. WireGuard alone does not need it."), 13, 0, Opis),
            new Napis(T("Gdy coś się zawiesi", "If something hangs"), 15, 2), new Rzad(_zabijWybrany, new Przycisk(T("Zakończ wszystkie siłą", "Kill all"), okno.ZabijWszystkie)), _wybranyBrak, _aplikacja,
            new Napis(T("O programie", "About"), 15, 2),
            new Napis($"{Application.ProductName} {Application.ProductVersion.Split('+')[0]}. {T("Klient WireGuard dla Windows z VXLAN-em jako dodatkiem", "WireGuard client for Windows with optional VXLAN")}.\n{a.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright}\n" +
                T("Wolne oprogramowanie na licencji GNU GPL 3, bez żadnej gwarancji. Kod i oryginalna wersja: ", "Free software under the GNU GPL 3, without any warranty. Source code and original version: ") + "github.com/zaba44/WG-Frog\n\n" +
                T("Tunel: biblioteka wireguard.dll, © WireGuard LLC. To nie jest oficjalny program projektu WireGuard.\nKarta VXLAN: sterownik TAP-Windows6, © OpenVPN, licencja GPL v2, github.com/OpenVPN/tap-windows6", "Tunnel: wireguard.dll library, © WireGuard LLC. This is not an official WireGuard project program.\nVXLAN adapter: TAP-Windows6 driver, © OpenVPN, GPL v2, github.com/OpenVPN/tap-windows6"), 13, 0, Opis));
        Odswiez();
    }

    public override Strona Odtworz() => new StronaUstawien(_okno);

    public override void Odswiez()
    {
        if (_tyk++ % 3 != 0 && !_okno.Zajety) return;   // karta i uslugi nie zmieniaja sie co sekunde, a pytanie o nie kosztuje
        bool jest = _okno.JestKarta;
        _karta.Ustaw(jest ? T("Założona", "Installed") : T("Nie ma jej w Windows", "Not present in Windows"));
        _zmienKarte.Ustaw(jest ? T("Usuń kartę", "Remove adapter") : T("Załóż kartę", "Create adapter"));
        _zmienKarte.Enabled = !_okno.Zajety && !(jest && _okno.KartaZajeta);
        _usluga.Ustaw(_okno.OpisUslugi);
        _usunUsluge.Enabled = _okno.JestUsluga && !_okno.Zajety;
        TunelProcesInfo? w = _okno.Wybrany;
        _zabijWybrany.Enabled = w is { Aktywny: true };
        _wybranyBrak.Ustaw(w == null ? T("Nie ma żadnego tunelu.", "There are no tunnels.") : w.Aktywny ? T($"Wybrany tunel: „{w.Nazwa}”.", $"Selected tunnel: “{w.Nazwa}”.") : T($"Wybrany tunel „{w.Nazwa}” nie jest włączony.", $"The selected tunnel “{w.Nazwa}” is not on."));
        _odswiezanie = true;
        _zWindows.Checked = _okno.StartZWindows;
        _odswiezanie = false;

        List<string> inne = _okno.TuneleAplikacji;
        string teraz = string.Join('|', inne);
        if (teraz == _tuneleAplikacji) return;
        _tuneleAplikacji = teraz;
        foreach (Control c in _aplikacja.Controls.Cast<Control>().ToArray()) c.Dispose();
        _aplikacja.Controls.Add(new Napis(inne.Count == 0 ? T("Aplikacja WireGuard nie ma teraz włączonych tuneli.", "The WireGuard app has no active tunnels right now.") : T("Tunele włączone w aplikacji WireGuard:", "Tunnels active in the WireGuard app:"), 13, 0, Opis));
        if (inne.Count > 0) _aplikacja.Controls.Add(new Rzad([.. inne.Select(n => new Przycisk(T($"Zatrzymaj „{n}”", $"Stop “{n}”"), () => _okno.ZatrzymajAplikacji(n)))]));
        Uklad.Przelicz(_aplikacja);
    }

    public void OdswiezTeraz()
    {
        _tyk = 0;
        Odswiez();
    }
}
