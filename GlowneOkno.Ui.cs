// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Diagnostics;
using FrogVXLAN.Kontrolki;
using FrogVXLAN.Okna;
using FrogVXLAN.Procesy;
using FrogVXLAN.Siec;
using FrogVXLAN.Zabezpieczenia;
using static FrogVXLAN.Kontrolki.Wyglad;

namespace FrogVXLAN;

/// <summary>Rama okna: naglowek, zmiana ekranow, motyw, skala, zasobnik.</summary>
partial class GlowneOkno : IOkno, StronaUstawien.IUstawienia
{
    private const string Wsparcie = "https://cuplink.to/zaba44";

    private Panel _naglowek = null!, _miejsce = null!;
    private Rzad _nawigacja = null!, _klodka = null!;
    private PasekStanu _pasek = null!;
    private Przycisk _doTuneli = null!, _doUstawien = null!, _doPomocy = null!;
    private Strona? _strona;
    private Zasobnik? _zasobnik;
    private TunelProces? _zaznaczony;
    private readonly List<string> _linie = [];
    private bool _startZWindows, _buduje;

    private void ZbudujOkno()
    {
        Text = "WG-Frog";
        AutoScaleMode = AutoScaleMode.None;   // skaluje Wyglad.S, a zmiana skali buduje ekran od nowa
        StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true;
        KeyPreview = true;
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { /* zostaje domyslna */ }
        _ = Handle;   // teraz znana jest skala ekranu, a dziennik moze pisac z innych watkow
        Skala = DeviceDpi / 96f;
        Rectangle ekran = Screen.FromControl(this).WorkingArea;
        ClientSize = new Size(Math.Min(S(1040), ekran.Width - S(40)), Math.Min(S(750), ekran.Height - S(60)));
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape && _strona is not (StronaTuneli or StronaPusta) && !Zablokowane) { e.Handled = true; PokazGlowna(); } };
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += ZmianaWSystemie;
    }

    private void ZmianaWSystemie(object? nadawca, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (_magazyn.Ustawienia.Motyw == Motyw.JakWindows && IsHandleCreated) BeginInvoke(() => { if (SystemCiemny() != Ciemny) Przebuduj(); });
    }

    /// <summary>Rysuje cale okno od nowa wedlug motywu i skali. Wpisany tekst i rozpoczete pytanie przechodza do nowego ekranu.</summary>
    private void Przebuduj()
    {
        if (_buduje) return;
        _buduje = true;
        try
        {
            Wyglad.Ustaw(_magazyn.Ustawienia.Motyw switch { Motyw.Jasny => false, Motyw.Ciemny => true, _ => SystemCiemny() });
            SuspendLayout();
            Strona? stara = _strona;
            Control[] dotad = [.. Controls.Cast<Control>()];
            BackColor = Tlo;
            PasekTytulu(this);
            MinimumSize = SizeFromClientSize(new Size(S(760), S(520)));

            _doTuneli = new Przycisk(T("Tunele", "Tunnels"), () => PokazGlowna(), Rodzaj.Plaski);
            _doUstawien = new Przycisk(T("Ustawienia", "Settings"), PokazUstawienia, Rodzaj.Plaski, Ikona.Ustawienia);
            _doPomocy = new Przycisk(T("Pomoc", "Help"), PokazPomoc, Rodzaj.Plaski);
            var motyw = new Przycisk("", () => BeginInvoke(() =>
            {
                _magazyn.Ustawienia.Motyw = Ciemny ? Motyw.Jasny : Motyw.Ciemny;
                ZmienionoUstawienia(true);
            }), Rodzaj.Plaski, Ciemny ? Ikona.Slonce : Ikona.Ksiezyc) { AccessibleName = T("Zmień motyw", "Change theme") };
            var zakoncz = new Przycisk(T("Zakończ", "Quit"), () => BeginInvoke(async () => await Zakoncz(true)), Rodzaj.Plaski);
            var wsparcie = new Przycisk(T("♥ Wsparcie", "♥ Support"), () => OtworzAdres(Wsparcie), Rodzaj.Wsparcie);
            _naglowek = new Rzad(new Logo(), new Napis("WG-Frog", 20, 2), _nawigacja = new Rzad(_doTuneli, _doUstawien, _doPomocy), new Rozpychacz(), _klodka = new Rzad(new Przycisk(T("Zablokuj", "Lock"), Zablokuj, Rodzaj.Plaski, Ikona.Klodka)), motyw, zakoncz, wsparcie)
            {
                Dock = DockStyle.Top, Height = S(52), BackColor = Tafla, Padding = new Padding(S(16), 0, S(16), S(2)),
            };
            _naglowek.Paint += (_, e) => { using var p = new Pen(Obrys); e.Graphics.DrawLine(p, 0, _naglowek.Height - 1, _naglowek.Width, _naglowek.Height - 1); };
            _miejsce = new Panel { Dock = DockStyle.Fill, BackColor = Tlo };
            _pasek = new PasekStanu(this, PokazWlaczone) { Dock = DockStyle.Top, Height = S(40) };
            Controls.Add(_miejsce);
            Controls.Add(_pasek);
            Controls.Add(_naglowek);
            _strona = null;
            Wstaw(stara?.Odtworz() ?? Glowna());
            foreach (Control c in dotad) c.Dispose();
            ResumeLayout();
        }
        finally { _buduje = false; }
        Odswiez();
    }

    private sealed class Logo : Control
    {
        public Logo()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            SetStyle(ControlStyles.Selectable, false);
        }
        public override Size GetPreferredSize(Size m) => new(S(40), S(40));
        protected override void OnPaint(PaintEventArgs e) => RysujObraz(e.Graphics, Zaba, ClientRectangle);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Skala = e.DeviceDpiNew / 96f;
        Przebuduj();
    }

    // Do testow wygladu
    internal void PokazDoTestu(Strona s) => Przejdz(s, false);
    internal void Siec(string karta, string brama, string mac, string wifi) { _czujka.Miejsca = [new(karta, brama, mac, wifi)]; _strona?.Odswiez(); }
    internal void UstawSkale(float skala)
    {
        Skala = skala;
        ClientSize = new Size(S(1040), S(750));
        Przebuduj();
    }

    private Strona Glowna() => _tunele.Count == 0 ? new StronaPusta(this) : new StronaTuneli(this);

    private void Wstaw(Strona s)
    {
        Strona? stara = _strona;
        _strona = s;
        _miejsce.SuspendLayout();
        _miejsce.Controls.Add(s);
        s.BringToFront();
        stara?.Dispose();
        _miejsce.ResumeLayout();
        _doTuneli.Wybrany = s is StronaTuneli or StronaPusta;
        _doPomocy.Wybrany = s is StronaPomocy;
        _doUstawien.Wybrany = s is StronaUstawien or StronaZabezpieczen or StronaSieci { Tunel: null };
        s.Odswiez();
        UlozBlokade();
    }

    /// <summary>False, gdy uzytkownik woli zostac przy niezapisanych zmianach.</summary>
    private bool Przejdz(Strona nowa, bool pytaj = true)
    {
        if (pytaj && _strona is { Zmieniona: true } && !Pytanie.Potwierdz(this, T("Wpisane zmiany nie są zapisane. Wyjść bez zapisywania?", "Your changes are not saved. Leave without saving?"), T("Wyjdź", "Leave")))
        {
            nowa.Dispose();
            return false;
        }
        Strona? stara = _strona;
        // Klikniety przycisk jest na starym ekranie, wiec niszczymy go dopiero po zakonczeniu obslugi klikniecia.
        _strona = null;
        stara?.Hide();
        Wstaw(nowa);
        if (stara != null)
        {
            stara.Porzucona();
            BeginInvoke(stara.Dispose);
        }
        return true;
    }

    /// <summary>Klikniecie w licznik: lista samych wlaczonych tuneli.</summary>
    private void PokazWlaczone()
    {
        IOkno o = this;
        if (_strona is not StronaTuneli)
        {
            PokazGlowna();
            if (_strona is not StronaTuneli) return;
        }
        (o.Filtr, o.Szukane) = (Filtr.Wlaczone, "");
        (_strona as StronaTuneli)!.ZmienionoFiltr();
    }

    /// <summary>Nowo dodany tunel nie moze zniknac za filtrem.</summary>
    private void PokazCalaListe()
    {
        IOkno o = this;
        (o.Filtr, o.Szukane) = (Filtr.Wszystkie, "");
    }

    private void PokazGlowna(bool pytaj = true) => Przejdz(Glowna(), pytaj);

    private void PokazPomoc()
    {
        if (_strona is not StronaPomocy) Przejdz(new StronaPomocy(() => PokazGlowna(), s => Przejdz(s)));
    }

    public void PokazUstawienia()
    {
        if (_strona is StronaUstawien) return;
        Przejdz(new StronaUstawien(this));
        Task.Run(StartZWindows.Wlaczony).ContinueWith(t => BeginInvoke(() =>
        {
            _startZWindows = t is { IsCompletedSuccessfully: true, Result: true };
            (_strona as StronaUstawien)?.OdswiezTeraz();
        }));
    }

    /// <summary>Wyciaga okno z zasobnika albo spod innych okien.</summary>
    private void Pokaz()
    {
        _zasobnik?.ZamknijDymek();
        ShowInTaskbar = true;
        _wolnoPokazac = true;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
        Odswiez();
        _blokada?.Fokus();
    }

    private static void OtworzAdres(string adres)
    {
        try { Process.Start(new ProcessStartInfo(adres) { UseShellExecute = true }); }
        catch (Exception e) { Pytanie.Ostrzez(null, T($"Nie udało się otworzyć przeglądarki ({e.Message}).\nAdres: {adres}", $"Could not open the browser ({e.Message}).\nAddress: {adres}")); }
    }

    private void Odswiez()
    {
        foreach (TunelProces t in _tunele) if (t.Faza != Faza.Polaczony) t.Kolizja = t.Pokrycie = "";
        if (Visible)
        {
            if (!Zablokowane) _strona?.Odswiez();
            _pasek.Odswiez();
        }
        _zasobnik?.Odswiez(null);
    }

    // IOkno

    IReadOnlyList<TunelProces> IOkno.Tunele => _tunele;
    private bool Zajety => _zajety || _przekazuje;
    bool IOkno.Zajety => Zajety;
    async void IOkno.Usun(TunelProces t) { if (WolnoZmieniac()) await Usun(t); }
    void IOkno.Dodaj() { if (WolnoZmieniac()) Dodaj(); }
    void IOkno.Importuj() { if (WolnoZmieniac()) Importuj(); }
    bool IOkno.SzczegolyRozwiniete { get; set; }
    string IOkno.TekstDziennika => string.Join("\r\n", _linie);

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public TunelProces? Zaznaczony
    {
        get => _zaznaczony;
        set { if (_zaznaczony == value) return; _zaznaczony = value; Odswiez(); }
    }

    async void IOkno.Przelacz(TunelProces t)
    {
        if (t.Aktywny ? WolnoRozlaczyc(t) : Wolno(Czynnosc.Laczenie, T($"Połączenie „{t.Profil.Nazwa}”", $"Connecting “{t.Profil.Nazwa}”"), t)) await Przelacz(t);
    }

    private bool WolnoRozlaczyc(params TunelProces[] t) => t.Length == 0 || Wolno(Czynnosc.Rozlaczanie, t.Length == 1 && !Zablokowane ? T($"Rozłączenie „{t[0].Profil.Nazwa}”", $"Disconnecting “{t[0].Profil.Nazwa}”") : T("Rozłączenie tuneli", "Disconnecting tunnels"), t);

    async void IOkno.RozwiazKolizje(TunelProces t)
    {
        // Te same pytanie co przy laczeniu. Rozlaczamy, bo inaczej wlasne trasy tunelu liczylyby sie jako zajete.
        if (!Wolno(TrzebaPytac(Czynnosc.Rozlaczanie, t) || TrzebaPytac(Czynnosc.Laczenie, t), T("Ponowne połączenie tunelu", "Reconnecting the tunnel"))) return;
        await Rozlacz(t, false);
        await Polacz(t, zapytaj: true);
    }

    void IOkno.ZmienStart(TunelProces t, bool lacz)
    {
        if (WolnoZmieniac() && (!lacz || WolnoAutostart(t.Profil.Id)))
        {
            t.Profil.LaczPrzyStarcie = lacz;
            if (!lacz) _ponawiane.Remove(t);
            else t.Regula.Decyzja();   // zaznaczenie mowi, co bedzie przy starcie, a nie teraz
            t.ZaufanaTeraz = "";
            Zapisz();
        }
        Odswiez();
    }

    void IOkno.ZmienUlubiony(TunelProces t, bool ulubiony)
    {
        t.Profil.Ulubiony = ulubiony;
        Zapisz();
        Odswiez();
    }

    async void IOkno.RozlaczWszystkie()
    {
        string[] n = [.. _tunele.Where(t => t.Aktywny).Select(t => t.Profil.Nazwa)];
        if (n.Length == 0 || n.Length > 1 && !Pytanie.Potwierdz(this, T($"Rozłączyć wszystkie włączone tunele ({n.Length})? {string.Join(", ", n)}.", $"Disconnect all active tunnels ({n.Length})? {string.Join(", ", n)}."), T("Rozłącz", "Disconnect"))) return;
        await RozlaczWszystkieZaZgoda();
    }

    Filtr IOkno.Filtr { get; set; }
    string IOkno.Szukane { get; set; } = "";
    bool IOkno.ListaSzczegolowa
    {
        get => _magazyn.Ustawienia.ListaSzczegolowa;
        set { _magazyn.Ustawienia.ListaSzczegolowa = value; Zapisz(); }
    }

    // Ustawienia

    Ustawienia StronaUstawien.IUstawienia.Ustawienia => _magazyn.Ustawienia;
    bool StronaUstawien.IUstawienia.StartZWindows => _startZWindows;
    bool StronaUstawien.IUstawienia.JestKarta => InstalatorKarty.Znajdz() != null;
    bool StronaUstawien.IUstawienia.KartaZajeta => _tunele.Any(t => t.Aktywny && t.Profil.Vxlan != null);
    bool StronaUstawien.IUstawienia.Zajety => Zajety;
    StronaUstawien.TunelProcesInfo? StronaUstawien.IUstawienia.Wybrany => _zaznaczony is { } t ? new(t.Profil.Nazwa, t.Aktywny) : null;
    List<string> StronaUstawien.IUstawienia.TuneleAplikacji => TunelAplikacji.Dzialajace();
    void StronaUstawien.IUstawienia.Wroc() => PokazGlowna();

    async void StronaUstawien.IUstawienia.UstawStartZWindows(bool wlacz)
    {
        if (await Wykonaj(() => StartZWindows.Ustaw(wlacz))) _startZWindows = wlacz;
        else Pytanie.Ostrzez(this, T("Nie udało się zmienić startu z Windows. Szczegóły są w dzienniku.", "Could not change starting with Windows. See the log for details."));
        (_strona as StronaUstawien)?.OdswiezTeraz();
    }

    public void ZmienionoUstawienia(bool motyw)
    {
        Zapisz();
        if (motyw) Przebuduj();
    }

    async void StronaUstawien.IUstawienia.ZmienKarte(bool zaloz)
    {
        if (_zajety) return;
        if (!zaloz && !Pytanie.Potwierdz(this, T("Usunąć kartę VXLAN z Windows? Można ją potem założyć od nowa.", "Remove the VXLAN adapter from Windows? You can create it again later."), T("Usuń kartę", "Remove adapter"), true)) return;
        if (!await Wykonaj(() => { if (zaloz) InstalatorKarty.Zaloz(Dziennik); else InstalatorKarty.Usun(Dziennik); }))
            Pytanie.Ostrzez(this, T("Nie udało się. Szczegóły są w dzienniku.", "That did not work. See the log for details."));
        (_strona as StronaUstawien)?.OdswiezTeraz();
    }

    async void StronaUstawien.IUstawienia.ZabijWybrany()
    {
        if (_zaznaczony is { Aktywny: true } t && WolnoRozlaczyc(t)) await Rozlacz(t, sila: true);
        (_strona as StronaUstawien)?.OdswiezTeraz();
    }

    async void StronaUstawien.IUstawienia.ZabijWszystkie()
    {
        if (!_zajety && WolnoRozlaczyc([.. _tunele.Where(t => t.Aktywny)])) await ZabijWszystkie();
        (_strona as StronaUstawien)?.OdswiezTeraz();
    }

    async void StronaUstawien.IUstawienia.ZatrzymajAplikacji(string nazwa)
    {
        if (_zajety || !Pytanie.Potwierdz(this, T($"Zatrzymać tunel „{nazwa}” aplikacji WireGuard? Jeśli nie zareaguje w 10 sekund, jego proces zostanie zakończony siłą.", $"Stop the WireGuard app tunnel “{nazwa}”? If it does not respond within 10 seconds, its process will be killed."), T("Zatrzymaj", "Stop"), true)) return;
        if (!await Wykonaj(() => TunelAplikacji.Zatrzymaj(nazwa, Dziennik))) Pytanie.Ostrzez(this, T("Nie udało się zatrzymać tunelu. Szczegóły są w dzienniku.", "Could not stop the tunnel. See the log for details."));
        (_strona as StronaUstawien)?.OdswiezTeraz();
    }
}
