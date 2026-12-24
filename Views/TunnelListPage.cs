// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Kontrolki;
using FrogVXLAN.Procesy;
using static FrogVXLAN.Kontrolki.Wyglad;

namespace FrogVXLAN.Okna;

/// <summary>Pierwszy start: nie ma jeszcze zadnego tunelu.</summary>
internal sealed class StronaPusta : Strona
{
    private readonly IOkno _okno;
    private readonly Stos _srodek;

    private sealed class Obrazek : Control
    {
        public Obrazek() => SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        public override Size GetPreferredSize(Size m) => new(S(174), S(174));
        protected override void OnPaint(PaintEventArgs e) => RysujObraz(e.Graphics, Zaba, new Rectangle((Width - Height) / 2, 0, Height, Height));
    }

    /// <summary>Wysrodkowuje jedna kontrolke w poziomie.</summary>
    private sealed class Srodek(Control c) : Stos(c)
    {
        protected override int Rozloz(int szerokosc, int wysokosc, bool ustaw)
        {
            if (Controls.Count == 0) return 0;
            Control d = Controls[0];
            Size r = d.GetPreferredSize(Size.Empty);
            if (r.Width > szerokosc) r = d.GetPreferredSize(new Size(szerokosc, 0));
            if (ustaw) d.SetBounds((szerokosc - r.Width) / 2, 0, r.Width, r.Height);
            return r.Height;
        }
    }

    public StronaPusta(IOkno okno)
    {
        _okno = okno;
        _srodek = new Stos(new Obrazek(), new Srodek(new Napis(T("Dodaj pierwszy tunel", "Add your first tunnel"), 26, 2)),
            new Srodek(new Napis(T("Wklej konfigurację albo zaimportuj tunele z aplikacji WireGuard.", "Paste a configuration or import tunnels from the WireGuard app."), 14, 0, Opis)),
            new Srodek(new Rzad(new Przycisk(T("Dodaj", "Add"), okno.Dodaj, Rodzaj.Glowny, Ikona.Plus), new Przycisk("Import…", okno.Importuj)))) { Odstep = 14 };
        Controls.Add(_srodek);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (_srodek == null) return;
        int w = Math.Min(Width - S(40), S(560)), h = _srodek.GetPreferredSize(new Size(w, 0)).Height;
        _srodek.SetBounds((Width - w) / 2, Math.Max(S(10), (Height - h) / 2 - S(20)), w, h);
    }

    public override Strona Odtworz() => new StronaPusta(_okno);
}

internal sealed class StronaTuneli : Strona
{
    private readonly IOkno _okno;
    private readonly Stos _lewa, _prawa;
    private readonly Stos _wiersze = new() { Odstep = 0 };
    private readonly Grupa _grWlaczone = new(), _grPozostale = new();
    private readonly Napis _nic = new("", 14, 0, Opis);
    private readonly Przewijany _lista;
    private readonly Pole _szukaj;
    private readonly Przycisk[] _filtry;
    private readonly Przycisk _zwarty, _pelny;
    private readonly Napis _licznik, _nazwa;
    private readonly PoleWyboru _start, _przed, _ulubiony;
    private readonly Napis _sieci;
    private readonly Rzad _wierszSieci;
    private readonly Przycisk _zmien, _usun, _polacz;
    private readonly KartaPolaczenia _polaczenie;
    private readonly PasekKolizji _kolizja;
    private readonly KartaRuchu _ruch = new();
    private readonly Pole _szczegoly;
    private readonly Przewijany _przewijana;
    private readonly MenuTunelu _menu;
    private bool _odswiezanie, _pokazane;

    /// <summary>Po kliknieciu przelacznika lista chwile stoi, zeby drugi klik w to samo miejsce nie trafil w inny tunel.</summary>
    private long _nieruszajDo;

    public StronaTuneli(IOkno okno)
    {
        _okno = okno;
        _menu = new MenuTunelu(okno);
        _licznik = new Napis("", 18, 2);
        _szukaj = new Pole(okno.Szukane, podpowiedz: T("Szukaj po nazwie lub adresie", "Search by name or address"));
        _szukaj.Wnetrze.AccessibleName = T("Szukaj tunelu", "Search for a tunnel");
        _szukaj.Wnetrze.TextChanged += (_, _) => { if (okno.Szukane == _szukaj.Wartosc) return; okno.Szukane = _szukaj.Wartosc; Uporzadkuj(true); };
        _szukaj.Wnetrze.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) _szukaj.Wartosc = "";
            else if (e.KeyCode is Keys.Down or Keys.Enter && Widoczne().FirstOrDefault() is { } w) { okno.Zaznaczony = w.Tunel; w.Focus(); }
            else return;
            e.SuppressKeyPress = e.Handled = true;
        };
        _filtry = [.. new[] { T("Wszystkie", "All"), T("Włączone", "Active"), T("Ulubione", "Favourites") }.Select((n, i) => new Przycisk(n, () => { okno.Filtr = (Filtr)i; ZmienionoFiltr(); }, Rodzaj.Filtr))];
        _zwarty = new Przycisk(T("Zwarty", "Compact"), () => UstawWidok(false), Rodzaj.Filtr);
        _pelny = new Przycisk(T("Szczegółowy", "Detailed"), () => UstawWidok(true), Rodzaj.Filtr);
        _wiersze.Controls.AddRange([_grWlaczone, _grPozostale, _nic]);
        _lista = new Przewijany(_wiersze) { Tag = "reszta", BackColor = Tafla };
        _lewa = new Stos(new Rzad(_licznik, new Rozpychacz(), new Przycisk("Import…", okno.Importuj), new Przycisk(T("Dodaj", "Add"), okno.Dodaj, Rodzaj.Glowny, Ikona.Plus)),
            _szukaj, new Rzad(_filtry) { Odstep = 6 }, _lista,
            new Rzad(_zwarty, _pelny, new Rozpychacz(), new Przycisk(T("Eksport…", "Export…"), okno.Eksportuj, Rodzaj.Filtr)) { Odstep = 6 }) { BackColor = Tafla, Odstep = 10 };
        _lewa.Paint += (_, e) =>
        {
            using var p = new Pen(Obrys);
            e.Graphics.DrawLine(p, _lewa.Width - 1, 0, _lewa.Width - 1, _lewa.Height);
        };

        _nazwa = new Napis("", 23, 2) { Skracany = true };
        _start = new PoleWyboru(T("Łącz przy starcie", "Connect at startup"), false);
        _start.CheckedChanged += (_, _) => { if (!_odswiezanie) Dla(t => okno.ZmienStart(t, _start.Checked)); };
        _przed = new PoleWyboru(T("Przed zalogowaniem", "Before sign-in"), false);
        _przed.CheckedChanged += (_, _) => { if (!_odswiezanie) Dla(t => okno.ZmienPrzedLogowaniem(t, _przed.Checked)); };
        _ulubiony = new PoleWyboru(T("Ulubiony", "Favourite"), false);
        _ulubiony.CheckedChanged += (_, _) => { if (!_odswiezanie) Dla(t => okno.ZmienUlubiony(t, _ulubiony.Checked)); };
        _sieci = new Napis("", 13, 0, Opis) { Skracany = true };
        _wierszSieci = new Rzad(_sieci, new Przycisk(T("Zaufane sieci…", "Trusted networks…"), () => Dla(okno.UstawSieci), Rodzaj.Filtr));
        _zmien = new Przycisk(T("Zmień", "Edit"), () => Dla(okno.Edytuj));
        _usun = new Przycisk(T("Usuń", "Delete"), () => Dla(okno.Usun));
        _polacz = new Przycisk(T("Rozłącz", "Disconnect"), () => Dla(okno.Przelacz));
        _polaczenie = new KartaPolaczenia(() => Dla(okno.MikroTik));
        _kolizja = new PasekKolizji(() => Dla(okno.RozwiazKolizje));
        _szczegoly = new Pole("", 14, tylkoOdczyt: true);
        var rozwin = new Przycisk(T("Szczegóły i dziennik", "Details and log"), () => { okno.SzczegolyRozwiniete = !okno.SzczegolyRozwiniete; Rozwin(); }, Rodzaj.Plaski, Ikona.WDol);
        _prawa = new Stos(new Rzad(_nazwa, new Rozpychacz(), _polacz), new Rzad(_start, _przed, _ulubiony, new Rozpychacz(), _zmien, _usun), _wierszSieci, _polaczenie, _kolizja, _ruch, new Rzad(rozwin));
        _przewijana = new Przewijany(_prawa) { Padding = new Padding(S(20), S(16), S(20), S(16)) };
        Controls.AddRange([_lewa, _przewijana]);
        Rozwin();
        Odswiez();
    }

    private void Dla(Action<TunelProces> co)
    {
        if (_okno.Zaznaczony is { } t) co(t);
    }

    private void Rozwin()
    {
        bool jest = _prawa.Controls.Contains(_szczegoly), ma = _okno.SzczegolyRozwiniete;
        if (jest == ma) return;
        if (ma) _prawa.Controls.Add(_szczegoly); else _prawa.Controls.Remove(_szczegoly);
        Uklad.Przelicz(_prawa);
        Odswiez();
        if (ma && IsHandleCreated) _przewijana.NaKoniec();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _szczegoly.Dispose();   // zwiniete pole nie nalezy do okna, wiec samo by sie nie zwolnilo
            _menu.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (_lewa == null || _przewijana == null) return;
        int w = Math.Clamp(Width * 37 / 100, S(322), S(420)), m = S(Width < S(900) ? 10 : 16);
        if (_lewa.Padding.Left != m) _lewa.Padding = new Padding(m, m, m, S(8));
        int b = S(Width < S(900) ? 12 : 20);
        if (_przewijana.Padding.Left != b) _przewijana.Padding = new Padding(b, m, b, m);
        _lewa.SetBounds(0, 0, w, Height);
        _przewijana.SetBounds(w, 0, Width - w, Height);
    }

    public override Strona Odtworz() => new StronaTuneli(_okno);

    public override void Odswiez()
    {
        if (!Wiersze.Select(w => w.Tunel).ToHashSet().SetEquals(_okno.Tunele))
        {
            _wiersze.SuspendLayout();
            foreach (WierszTunelu w in Wiersze.ToArray()) w.Dispose();
            foreach (TunelProces t in _okno.Tunele) _wiersze.Controls.Add(new WierszTunelu(t, _okno, () => _nieruszajDo = Environment.TickCount64 + 1500) { ContextMenuStrip = _menu });
            _wiersze.ResumeLayout(false);
            _licznik.Ustaw(T($"Tunele · {_okno.Tunele.Count}", $"Tunnels · {_okno.Tunele.Count}"));
            _narysowany = null;
        }
        Uporzadkuj(false);
        foreach (WierszTunelu w in Wiersze) w.Odswiez();

        if (_okno.Zaznaczony is not { } z) return;
        _odswiezanie = true;
        _nazwa.Ustaw(z.Profil.Nazwa);
        _start.Checked = z.Profil.LaczPrzyStarcie || z.Usluga != null;
        _start.Enabled = z.Usluga == null;   // usluga laczy go zawsze
        _przed.Checked = z.Usluga != null;
        _przed.Enabled = !_okno.Zajety && z.Faza != Faza.Rozlaczanie;
        _ulubiony.Checked = z.Profil.Ulubiony;
        _odswiezanie = false;
        string sieci = _okno.NazwySieci(z);
        _sieci.Ustaw(sieci.Length > 0 ? T($"Łączy się sam poza {(sieci.Contains(", ") ? "sieciami" : "siecią")}: {sieci}", $"Connects automatically outside: {sieci}") : T("Łączy się sam w każdej sieci.", "Connects automatically on every network."));
        _wierszSieci.Pomijaj(!z.Profil.LaczPrzyStarcie && z.Usluga == null);
        _usun.Enabled = !z.Aktywny && !_okno.Zajety;
        _zmien.Ustaw(z.Aktywny ? T("Podgląd", "View") : T("Zmień", "Edit"));
        _zmien.Enabled = z.Aktywny ? z.Profil.MaWireGuard : !_okno.Zajety;
        _polacz.Ustaw(z.Aktywny ? T("Rozłącz", "Disconnect") : T("Połącz", "Connect"));
        _polacz.Enabled = z.Aktywny ? z.Faza != Faza.Rozlaczanie : !_okno.Zajety;
        _polaczenie.Ustaw(z);
        _kolizja.Ustaw(z.Aktywny ? z.Kolizja : "", z.Aktywny ? z.Pokrycie : "");
        _ruch.Ustaw(z);
        if (_okno.SzczegolyRozwiniete) PokazSzczegoly(z);
    }

    private IEnumerable<WierszTunelu> Wiersze => _wiersze.Controls.OfType<WierszTunelu>();
    private IEnumerable<WierszTunelu> Widoczne() => Wiersze.Where(w => !w.Pomin);

    public void ZmienionoFiltr()
    {
        _szukaj.Wartosc = _okno.Szukane;
        Uporzadkuj(true);
    }

    private void UstawWidok(bool pelny)
    {
        if (_okno.ListaSzczegolowa == pelny) return;
        _okno.ListaSzczegolowa = pelny;
        Uporzadkuj(true);
        if (Wiersze.FirstOrDefault(w => w.Tunel == _okno.Zaznaczony && !w.Pomin) is { } w) _lista.Doprowadz(w);
    }

    private static bool Pasuje(TunelProces t, string s)
    {
        if (s.Length == 0) return true;
        bool Ma(string x) => x.Contains(s, StringComparison.CurrentCultureIgnoreCase);
        return Ma(t.Profil.Nazwa) || Ma(t.Konce.Adres) || Ma(t.Konce.Serwer);   // odszyfrowanie tylko przy szukaniu
    }

    private string? _narysowany;

    /// <summary>
    /// Wlaczone na gorze, reszta pod nimi, obie czesci alfabetycznie. Wiersze tylko sie przestawiaja i chowaja, nie powstaja
    /// od nowa, wiec lista nie miga, nie gubi miejsca przewiniecia ani klawiatury.
    /// </summary>
    private void Uporzadkuj(bool odRazu)
    {
        if (!odRazu && _narysowany != null && Environment.TickCount64 < _nieruszajDo) return;
        for (int i = 0; i < _filtry.Length; i++) _filtry[i].Wybrany = i == (int)_okno.Filtr;
        _zwarty.Wybrany = !_okno.ListaSzczegolowa;
        _pelny.Wybrany = _okno.ListaSzczegolowa;
        string s = _okno.Szukane.Trim();
        WierszTunelu[] pasujace = [.. Wiersze.Where(w => Pasuje(w.Tunel, s) && _okno.Filtr switch { Filtr.Wlaczone => Stany.Wlaczony(w.Tunel), Filtr.Ulubione => w.Tunel.Profil.Ulubiony, _ => true })
            .OrderBy(w => w.Tunel.Profil.Nazwa, StringComparer.CurrentCultureIgnoreCase)];
        WierszTunelu[] wlaczone = [.. pasujace.Where(w => Stany.Wlaczony(w.Tunel))], reszta = [.. pasujace.Where(w => !Stany.Wlaczony(w.Tunel))];
        string teraz = $"{_okno.ListaSzczegolowa}|{_okno.Filtr}|{s}|{string.Join(',', wlaczone.Select(w => w.Tunel.Profil.Id))}|{string.Join(',', reszta.Select(w => w.Tunel.Profil.Id))}";
        if (teraz == _narysowany) return;
        bool nowaLista = odRazu && _narysowany != null;
        _narysowany = teraz;

        _wiersze.SuspendLayout();
        _grWlaczone.Ustaw($"{(wlaczone.Any(w => !w.Tunel.Aktywny) ? T("Włączone i nieudane", "Active and failed") : T("Włączone", "Active"))} · {wlaczone.Length}", wlaczone.Length == 0);
        _grPozostale.Ustaw(T($"Pozostałe · {reszta.Length}", $"Other · {reszta.Length}"), reszta.Length == 0 || wlaczone.Length == 0);
        _nic.Pomin = pasujace.Length > 0;
        _nic.Ustaw(s.Length > 0 ? T("Nie ma takiego tunelu.", "No such tunnel.") : _okno.Filtr == Filtr.Wlaczone ? T("Żaden tunel nie jest włączony.", "No tunnel is on.") : T("Oznacz tunel gwiazdką, a pojawi się tutaj.", "Mark a tunnel with a star and it will appear here."));
        var zbior = pasujace.ToHashSet();
        foreach (WierszTunelu w in Wiersze) w.Ustaw(!zbior.Contains(w), _okno.ListaSzczegolowa);
        Control[] kolejno = [_grWlaczone, .. wlaczone, _grPozostale, .. reszta, _nic];
        for (int i = 0; i < kolejno.Length; i++)
        {
            if (_wiersze.Controls.GetChildIndex(kolejno[i]) != i) _wiersze.Controls.SetChildIndex(kolejno[i], i);
            kolejno[i].TabIndex = i;
        }
        _wiersze.ResumeLayout(false);
        Uklad.Przelicz(_wiersze);
        if (nowaLista) _lista.NaPoczatek();
        else if (_nieruszajDo > 0 && Wiersze.FirstOrDefault(w => w.Tunel == _okno.Zaznaczony && !w.Pomin && Stany.Wlaczony(w.Tunel)) is { } wlaczony)
            _lista.Doprowadz(wlaczony);   // wlaczony z dolu listy przeszedl na gore, wiec idziemy za nim
        _nieruszajDo = 0;
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        // Ekran powstaje od nowa po kazdym powrocie z edycji. Przy dlugiej liscie wybrany tunel bylby poza widokiem.
        if (!Visible || _pokazane || !IsHandleCreated) return;
        _pokazane = true;
        BeginInvoke(() => { if (Wiersze.FirstOrDefault(w => w.Tunel == _okno.Zaznaczony && !w.Pomin) is { } w) _lista.Doprowadz(w); });
    }

    private void PokazSzczegoly(TunelProces t)
    {
        var l = new List<string>();
        if (t.Faza == Faza.Blad) l.Add(T("Błąd: ", "Error: ") + t.Blad);
        if (t.Kolizja.Length > 0) l.Add(t.Kolizja);
        if (t.Pokrycie.Length > 0) l.Add(t.Pokrycie);
        if (t.Stan is { } s)
        {
            if (t.Profil.MaWireGuard)
            {
                l.Add(T($"Trasy: {(t.Ostatnie?.Trasy is { Count: > 0 } r ? string.Join(", ", r) : "brak")}", $"Routes: {(t.Ostatnie?.Trasy is { Count: > 0 } r2 ? string.Join(", ", r2) : "none")}"));
                l.Add(T($"Klucz publiczny tego komputera: {s.KluczPubliczny}", $"This computer's public key: {s.KluczPubliczny}"));
            }
            if (s.Vxlan != null) l.Add(T($"VXLAN: {s.Vxlan}. Ramki: {s.VxlanLiczniki}", $"VXLAN: {s.Vxlan}. Frames: {s.VxlanLiczniki}"));
        }
        string tekst = (l.Count > 0 ? string.Join("\r\n", l) + "\r\n\r\n" : "") + _okno.TekstDziennika;
        TextBox p = _szczegoly.Wnetrze;
        if (p.Text == tekst || p.SelectionLength > 0) return;   // nie kasujemy zaznaczenia w trakcie kopiowania
        p.Text = tekst;
        p.SelectionStart = tekst.Length;
        if (p.IsHandleCreated) p.ScrollToCaret();
    }
}

/// <summary>Naglowek czesci listy.</summary>
internal sealed class Grupa : Control, IPomijana
{
    public bool Pomin { get; private set; }

    public Grupa()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        AccessibleRole = AccessibleRole.StaticText;
    }

    public void Ustaw(string tekst, bool pomin)
    {
        (Text, Pomin, Visible) = (tekst, pomin, !pomin);
        Invalidate();
    }

    public override Size GetPreferredSize(Size m) => new(m.Width, S(28));

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Tafla);
        Pisz(e.Graphics, Text, F(12, 1), Opis, new Rectangle(S(8), S(6), Width - S(8), Height - S(8)));
    }
}

/// <summary>Jeden tunel na liscie: jedna linijka albo, w widoku szczegolowym, trzy.</summary>
internal sealed class WierszTunelu : Control, IPomijana
{
    private readonly IOkno _okno;
    private readonly Przelacznik _przelacznik;
    private string _narysowane = "";
    private bool _nad, _pelny;

    public TunelProces Tunel { get; }
    public bool Pomin { get; private set; }

    public WierszTunelu(TunelProces t, IOkno okno, Action przelaczono)
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        (Tunel, _okno) = (t, okno);
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.ListItem;
        _przelacznik = new Przelacznik(T("Tunel ", "Tunnel ") + t.Profil.Nazwa, () => { przelaczono(); okno.Zaznaczony = t; okno.Przelacz(t); });
        Controls.Add(_przelacznik);
    }

    public void Ustaw(bool pomin, bool pelny)
    {
        if (_pelny != pelny) { _pelny = pelny; Invalidate(); }
        if (Pomin == pomin) return;
        Pomin = pomin;
        Visible = !pomin;
    }

    public override Size GetPreferredSize(Size m) => new(m.Width, S(_pelny ? 78 : 34));

    private int WysokoscNazwy => _pelny ? S(38) : Height;
    private Rectangle Gwiazdka => new(_przelacznik.Left - S(28), (WysokoscNazwy - S(26)) / 2, S(26), S(26));

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (_przelacznik == null) return;
        Size r = _przelacznik.GetPreferredSize(Size.Empty);
        _przelacznik.SetBounds(Width - r.Width - S(9), (WysokoscNazwy - r.Height) / 2, r.Width, r.Height);
    }

    protected override void OnMouseEnter(EventArgs e) { _nad = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _nad = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) => Invalidate();
    protected override void OnLostFocus(EventArgs e) => Invalidate();

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && Gwiazdka.Contains(e.Location)) { _okno.ZmienUlubiony(Tunel, !Tunel.Profil.Ulubiony); return; }
        Focus();
        _okno.Zaznaczony = Tunel;
    }

    protected override bool IsInputKey(Keys k) => k is Keys.Up or Keys.Down or Keys.Enter || base.IsInputKey(k);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space) _okno.Zaznaczony = Tunel;
        else if (e.KeyCode is Keys.Up or Keys.Down)
        {
            WierszTunelu[] w = [.. Parent!.Controls.OfType<WierszTunelu>().Where(x => !x.Pomin)];
            int i = Array.IndexOf(w, this) + (e.KeyCode == Keys.Up ? -1 : 1);
            if (i < 0 || i >= w.Length) return;
            w[i].Focus();
            _okno.Zaznaczony = w[i].Tunel;
        }
        else return;
        e.Handled = true;
    }

    private (OpisStanu Stan, string Obok, string Ruch) Tresc()
    {
        bool on = Tunel.Aktywny;
        string vx = on && Tunel.Profil.Vxlan != null ? "VXLAN " + Stany.Vxlan(Tunel) : "", od = Stany.Od(Tunel);
        return (Stany.Opisz(Tunel), od + (od.Length > 0 && vx.Length > 0 ? " · " : "") + vx,
            on ? $"↓ {Stany.Bajty(Tunel.Stan?.Odebrane ?? 0)}   ↑ {Stany.Bajty(Tunel.Stan?.Wyslane ?? 0)}" : "");
    }

    /// <summary>Zwarty widok: przy dzialajacym tunelu ruch, przy kazdym innym stanie jego nazwa. Wylaczony nie potrzebuje opisu.</summary>
    private string Krotko(OpisStanu s)
    {
        if (!Stany.Wlaczony(Tunel)) return "";
        if (Tunel.Widok != Widok.Polaczony || Stany.Problem(Tunel)) return s.Tekst;
        double b = Math.Max(Tunel.Pomiar.Teraz.Odbior, Tunel.Pomiar.Teraz.Wysylanie);
        return b < 1024 ? T("Połączony", "Connected") : (Tunel.Pomiar.Teraz.Odbior >= Tunel.Pomiar.Teraz.Wysylanie ? "↓ " : "↑ ") + Stany.Bajty(b) + "/s";
    }

    public void Odswiez()
    {
        var (s, obok, ruch) = Tresc();
        string teraz = string.Join('|', Tunel.Profil.Nazwa, s.Tekst, obok, ruch, Krotko(s), _okno.Zaznaczony == Tunel, Tunel.Profil.LaczPrzyStarcie, Tunel.Usluga != null, Tunel.Profil.Ulubiony, Tunel.ZaufanaTeraz);
        _przelacznik.Enabled = Tunel.Faza != Faza.Rozlaczanie;
        if (_przelacznik.Checked != Tunel.Aktywny) _przelacznik.Checked = Tunel.Aktywny;
        if (teraz == _narysowane) return;
        _narysowane = teraz;
        Text = AccessibleName = $"{Tunel.Profil.Nazwa}, {s.Tekst}{(Tunel.Profil.Ulubiony ? ", ulubiony" : "")}";   // Text widza tez czytniki, ktore pytaja o tytul okna
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        bool wybrany = _okno.Zaznaczony == Tunel;
        Color tlo = wybrany ? Wybor : _nad ? Tlo : Tafla;
        g.Clear(wybrany ? Tafla : tlo);
        if (wybrany) Prostokat(g, ClientRectangle, 9, tlo, Akcent);
        else
        {
            using var linia = new Pen(Obrys);
            g.DrawLine(linia, 0, Height - 1, Width, Height - 1);
        }
        if (Focused && ShowFocusCues) Prostokat(g, ClientRectangle, 9, null, Akcent, 2 * Skala);
        if (_przelacznik.Podloze != tlo) { _przelacznik.Podloze = tlo; _przelacznik.Invalidate(); }
        Rectangle gw = Gwiazdka;
        RysujGwiazdke(g, new RectangleF(gw.X + S(5), gw.Y + S(5), S(16), S(16)), Tunel.Profil.Ulubiony);

        var (s, obok, ruch) = Tresc();
        int x = S(9), prawy = gw.X - S(4);
        string start = !_pelny && !Tunel.Aktywny && Tunel.ZaufanaTeraz.Length > 0 ? T("zaufana sieć", "trusted network") : Tunel.Usluga != null ? "↗ Windows" : Tunel.Profil.LaczPrzyStarcie ? "↗ Start" : "";
        if (!_pelny)
        {
            int b = S(15);
            if (Stany.Wlaczony(Tunel)) Rysuj(g, s.Ikona, new RectangleF(x, (Height - b) / 2f, b, b), s.Kolor, 3);
            else Prostokat(g, new Rectangle(x + S(4), (Height - S(7)) / 2, S(7), S(7)), 4, Tor);
            x += b + S(8);
            string krotko = Krotko(s);
            if (krotko.Length == 0) (krotko, s) = (start, s with { Kolor = Opis });
            int na = krotko.Length == 0 ? 0 : Math.Min(Zmierz(krotko, F(12)).Width, (prawy - x) * 55 / 100) + S(8);
            Pisz(g, Tunel.Profil.Nazwa, F(14, 1), Tekst, x, 0, Height - 1, prawy - x - na);
            if (na > 0) Pisz(g, krotko, F(12), s.Kolor, new Rectangle(prawy - na + S(8), 0, na - S(8), Height - 1));
            return;
        }
        int naStart = start.Length == 0 ? 0 : Zmierz(start, F(12)).Width + S(7);
        int k = Pisz(g, Tunel.Profil.Nazwa, F(16, 1), Tekst, x, S(6), S(24), prawy - x - naStart);
        if (naStart > 0) Pisz(g, start, F(12), Opis, k + S(7), S(7), S(24));
        k = Etykieta.Maluj(g, s.Ikona, s.Tekst, s.Kolor, s.Tlo, x, S(31), S(22), Width - 2 * x);
        Pisz(g, obok, F(12), Opis, k + S(7), S(31), S(22), Width - x - k - S(7));
        Pisz(g, ruch.Length > 0 ? ruch : "↓ —   ↑ —", F(12), Opis, x, S(55), S(18), Width - 2 * x);
    }
}
