// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Kontrolki;
using FrogVXLAN.Siec;
using static FrogVXLAN.Kontrolki.Wyglad;

namespace FrogVXLAN.Okna;

/// <summary>Zapamietywanie sieci. Bez tunelu to zakladka ustawien ze spisem, z tunelem wybor sieci, w ktorych ma byc rozlaczony.</summary>
internal sealed class StronaSieci : Strona
{
    internal interface ISieci
    {
        IReadOnlyList<ZaufanaSiec> Zaufane { get; }

        /// <summary>Null = jeszcze sprawdzamy.</summary>
        IReadOnlyList<Miejsce>? Teraz { get; }
        string Tunele(ZaufanaSiec s);
        ZaufanaSiec? Zapamietaj(Miejsce m, string nazwa, bool poWifi);
        bool Zapomnij(ZaufanaSiec s);
        void PokazOgolne();
        void PokazZabezpieczenia();
        void Wroc();
    }

    private readonly ISieci _okno;
    private readonly Action<List<Guid>>? _zapisz;
    private readonly HashSet<Guid> _wybrane, _poczatek;
    private readonly Stos _spis = new() { Odstep = 8 }, _teraz = new() { Odstep = 10 };
    private string _narysowane = "";
    private (Pole Nazwa, PoleWyboru Wifi, Miejsce M)[] _formularze = [];

    /// <summary>Null = zakladka ustawien.</summary>
    public string? Tunel { get; }

    public StronaSieci(ISieci okno, string? tunel = null, IEnumerable<Guid>? wybrane = null, Action<List<Guid>>? zapisz = null)
    {
        (_okno, Tunel, _zapisz) = (okno, tunel, zapisz);
        _wybrane = [.. wybrane ?? []];
        _poczatek = [.. _wybrane];
        static Napis O(string t) => new(t, 13, 0, Opis);
        Control[] reszta = [new Napis(T("Gdzie jestem teraz", "Where I am now"), 15, 2), _teraz,
            O(T("Sieć poznaję po routerze: jego numerze MAC i adresie. Działa to tak samo po kablu i po Wi-Fi. Jeśli w firmie kabel i Wi-Fi mają różne adresy, zapamiętaj je osobno.", "A network is recognised by its router: the MAC and IP address. It works the same over cable and Wi-Fi. If cable and Wi-Fi at work use different addresses, save both.")),
            O(T("Taki znak da się podrobić. Tunelu, który ma chronić ruch w obcych sieciach, lepiej tak nie ustawiać.", "This can be faked. Better not to use it for a tunnel that should protect traffic on untrusted networks."))];
        if (tunel == null)
            Arkusz(T("Ustawienia", "Settings"), okno.Wroc, [StronaUstawien.Zakladki(1, okno.PokazOgolne, () => { }, okno.PokazZabezpieczenia),
                O(T("W zaufanej sieci, na przykład w firmie, tunel do niej jest zbędny. Wybrane tunele same się w niej rozłączą, a poza nią połączą. ", "On a trusted network, for example at work, a tunnel to that place is not needed. The chosen tunnels disconnect there and connect everywhere else. ") +
                  T("Przy tunelu zaznacz „Łącz przy starcie” albo „Przed zalogowaniem” i kliknij „Zaufane sieci…”.", "On a tunnel, turn on “Connect at startup” or “Before sign-in” and click “Trusted networks…”.")),
                new Napis(T("Zapamiętane sieci", "Saved networks"), 15, 2), _spis, .. reszta]);
        else
            Arkusz(T($"Zaufane sieci: {tunel}", $"Trusted networks: {tunel}"), okno.Wroc, [O(T("W zaznaczonych sieciach ten tunel sam się rozłączy, a poza nimi połączy. Gdy połączysz go lub rozłączysz ręcznie, zostanie tak, aż wejdziesz do takiej sieci albo z niej wyjdziesz.", "This tunnel disconnects automatically on the selected networks and connects outside them. If you connect or disconnect it manually, it stays that way until you enter or leave such a network.")),
                new Napis(T("Rozłączaj, gdy jestem w sieci", "Disconnect when I am on"), 15, 2), _spis, .. reszta,
                new Rzad(new Rozpychacz(), new Przycisk(T("Anuluj", "Cancel"), okno.Wroc), new Przycisk(T("Zapisz", "Save"), () => _zapisz!([.. _wybrane]), Rodzaj.Glowny))]);
        Odswiez();
    }

    public override bool Zmieniona => !_wybrane.SetEquals(_poczatek);

    public override Strona Odtworz()
    {
        var s = new StronaSieci(_okno, Tunel, _poczatek, _zapisz);
        s._wybrane.Clear();
        s._wybrane.UnionWith(_wybrane);
        s._narysowane = "";
        s.Odswiez();
        foreach (var f in _formularze)
            if (Array.Find(s._formularze, x => x.M == f.M) is { Nazwa: not null } n) (n.Nazwa.Wartosc, n.Wifi.Checked) = (f.Nazwa.Wartosc, f.Wifi.Checked);
        return s;
    }

    public override void Odswiez()
    {
        string teraz = string.Join('|', _okno.Zaufane.Select(s => s.Id)) + "/" + (_okno.Teraz == null ? "?" : string.Join('|', _okno.Teraz));
        if (teraz == _narysowane) return;   // nie kasujemy nazwy w trakcie wpisywania
        _narysowane = teraz;
        Wyczysc(_spis);
        Wyczysc(_teraz);

        foreach (ZaufanaSiec s in _okno.Zaufane)
        {
            string opis = s.Opis + (_okno.Teraz?.Any(s.Pasuje) == true ? T(" · jesteś w niej teraz", " · you are on it now") : "");
            if (Tunel == null)
            {
                string tunele = _okno.Tunele(s);
                _spis.Controls.Add(new Rzad(new Stos(new Napis(s.Nazwa, 14, 1), new Napis(opis, 12, 0, Opis), new Napis(tunele.Length > 0 ? T("Rozłącza: ", "Disconnects: ") + tunele : T("Nie wybrano jej przy żadnym tunelu.", "Not selected for any tunnel."), 12, 0, Opis)) { Odstep = 2 },
                    new Rozpychacz(), new Przycisk(T("Zapomnij", "Forget"), () => BeginInvoke(() => { if (_okno.Zapomnij(s)) Odswiez(); }))));
                continue;
            }
            var pole = new PoleWyboru(s.Nazwa, _wybrane.Contains(s.Id));
            pole.CheckedChanged += (_, _) => { if (pole.Checked) _wybrane.Add(s.Id); else _wybrane.Remove(s.Id); };
            _spis.Controls.Add(new Stos(pole, new Napis(opis, 12, 0, Opis)) { Odstep = 2 });
        }
        if (_okno.Zaufane.Count == 0) _spis.Controls.Add(new Napis(T("Nie ma jeszcze żadnej. Dodasz ją poniżej, gdy będziesz na miejscu.", "None yet. You can add one below when you are there."), 13, 0, Opis));

        var formularze = new List<(Pole, PoleWyboru, Miejsce)>();
        if (_okno.Teraz is not { } m) _teraz.Controls.Add(new Napis(T("Sprawdzam…", "Checking…"), 13, 0, Opis));
        else if (m.Count == 0) _teraz.Controls.Add(new Napis(T("Komputer nie jest podłączony do żadnej sieci z routerem.", "The computer is not connected to any network with a router."), 13, 0, Opis));
        else foreach (Miejsce x in m) _teraz.Controls.Add(Jedno(x, formularze));
        _formularze = [.. formularze];
        Uklad.Przelicz(_spis);
        Uklad.Przelicz(_teraz);
    }

    private Control Jedno(Miejsce m, List<(Pole, PoleWyboru, Miejsce)> formularze)
    {
        string gdzie = T($"{(m.Wifi.Length > 0 ? $"Wi-Fi „{m.Wifi}”" : $"Karta „{m.Karta}”")}, router {m.Brama}", $"{(m.Wifi.Length > 0 ? $"Wi-Fi “{m.Wifi}”" : $"Adapter “{m.Karta}”")}, router {m.Brama}");
        if (_okno.Zaufane.FirstOrDefault(s => s.Pasuje(m)) is { } znana) return new Napis(T($"{gdzie}: to zapamiętana sieć „{znana.Nazwa}”.", $"{gdzie}: this is the saved network “{znana.Nazwa}”."), 14);
        if (!m.DaSieZapamietac) return new Napis($"{gdzie}: {(m.Mac.Length == 0 ? T("router nie odpowiada, więc nie da się jej zapamiętać.", "the router is not responding, so this network cannot be saved.") : T("takiego łącza nie da się zapamiętać.", "this kind of connection cannot be saved."))}", 14);
        var nazwa = new Pole(m.Wifi, podpowiedz: T("Nazwa, na przykład Firma", "Name, for example Office"));
        nazwa.Wnetrze.MaxLength = 32;
        nazwa.Wnetrze.AccessibleName = T("Nazwa sieci", "Network name");
        var wifi = new PoleWyboru(T($"Poznawaj ją też po samej nazwie Wi-Fi „{m.Wifi}”", $"Also recognise it by the Wi-Fi name “{m.Wifi}” alone"), false);
        formularze.Add((nazwa, wifi, m));
        var karta = new Stos(new Napis($"{gdzie}, MAC {m.Mac}", 14), nazwa) { Odstep = 7 };
        if (m.Wifi.Length > 0) karta.Controls.Add(wifi);
        karta.Controls.Add(new Rzad(new Przycisk(T("Zapamiętaj tę sieć", "Save this network"), () => BeginInvoke(() => Dodaj(m, nazwa.Wartosc.Trim(), wifi.Checked)))));
        return karta;
    }

    private void Dodaj(Miejsce m, string nazwa, bool poWifi)
    {
        if (nazwa.Length == 0 || _okno.Zaufane.Any(s => s.Nazwa.Equals(nazwa, StringComparison.CurrentCultureIgnoreCase)))
        {
            Pytanie.Ostrzez(this, nazwa.Length == 0 ? T("Wpisz nazwę sieci, na przykład „Firma”.", "Enter a network name, for example “Office”.") : T($"Sieć „{nazwa}” już jest. Wpisz inną nazwę.", $"The network “{nazwa}” already exists. Enter another name."));
            return;
        }
        if (_okno.Zapamietaj(m, nazwa, poWifi) is not { } s) return;
        if (Tunel != null) _wybrane.Add(s.Id);
        Odswiez();
    }

    private static void Wyczysc(Control c) { foreach (Control d in c.Controls.Cast<Control>().ToArray()) d.Dispose(); }
}
