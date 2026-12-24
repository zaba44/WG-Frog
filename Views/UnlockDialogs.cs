// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Kontrolki;
using FrogVXLAN.Zabezpieczenia;
using static FrogVXLAN.Kontrolki.Wyglad;

namespace FrogVXLAN.Okna;

/// <summary>Pole na PIN albo haslo glowne. Ta sama tresc na ekranie blokady i w malym oknie nad programem.</summary>
internal sealed class Odblokowanie : Stos
{
    private readonly Sejf _sejf;
    private readonly Func<bool> _zapisz;
    private readonly Action _dobrze;
    private readonly Napis _opis = new("", 14, 0, Opis), _blad = new("", 13, 0, Uwaga);
    private readonly Pole _pole = new("");
    private readonly Przycisk _zamiana;
    private readonly Rzad _wierszZamiany;
    private bool _haslo;

    /// <param name="zapisz">Zapis pliku: licznik prob musi przetrwac zabicie programu.</param>
    /// <param name="tylkoHaslo">Zmiana zabezpieczen wymaga hasla, PIN nie wystarcza.</param>
    public Odblokowanie(Sejf sejf, Func<bool> zapisz, Action dobrze, bool tylkoHaslo = false, Przycisk? anuluj = null)
    {
        (_sejf, _zapisz, _dobrze) = (sejf, zapisz, dobrze);
        Odstep = 12;
        _pole.Wnetrze.UseSystemPasswordChar = true;
        _pole.Wnetrze.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = e.Handled = true;
            Sprawdz();
        };
        _zamiana = new Przycisk("", () => Ustaw(!_haslo), Rodzaj.Plaski);
        _wierszZamiany = new Rzad(_zamiana);
        _wierszZamiany.Pomijaj(tylkoHaslo || !sejf.PinDziala);
        Control[] przyciski = anuluj == null ? [new Przycisk(T("Odblokuj", "Unlock"), Sprawdz, Rodzaj.Glowny)] : [anuluj, new Przycisk(T("Odblokuj", "Unlock"), Sprawdz, Rodzaj.Glowny)];
        Controls.AddRange([_opis, _pole, _blad, new Rzad([_wierszZamiany, new Rozpychacz(), .. przyciski])]);
        Ustaw(tylkoHaslo || !sejf.PinDziala);
    }

    private void Ustaw(bool haslo)
    {
        _haslo = haslo;
        _opis.Ustaw(!haslo ? T("Podaj PIN.", "Enter your PIN.")
            : _sejf.Obcy ? T("Te tunele zapisano na innym komputerze albo koncie Windows. Podaj hasło główne, a program przypisze je do tego komputera.", "These tunnels were saved on another computer or Windows account. Enter the master password and the program will assign them to this computer.")
            : !_sejf.Otwarty ? T("Podaj hasło główne, żeby odszyfrować tunele.", "Enter the master password to decrypt the tunnels.")
            : _sejf.Zasady.MaPin && !_sejf.PinDziala ? T("PIN został zablokowany po 5 błędnych próbach. Podaj hasło główne.", "The PIN is blocked after 5 wrong attempts. Enter the master password.")
            : T("Podaj hasło główne.", "Enter the master password."));
        _zamiana.Ustaw(haslo ? T("Użyj PIN-u", "Use PIN") : T("Użyj hasła głównego", "Use master password"));
        _pole.Wnetrze.AccessibleName = haslo ? T("Hasło główne", "Master password") : T("PIN", "PIN");
        Blad("");
        _pole.Wartosc = "";
        Fokus();
    }

    private void Blad(string t)
    {
        _blad.Ustaw(t);
        _blad.Pomin = t.Length == 0;
        Przelicz(_blad);
    }

    public void Fokus() => _pole.Wnetrze.Focus();

    private void Sprawdz()
    {
        string t = _pole.Wartosc;
        if (t.Length == 0) return;
        _pole.Wartosc = "";
        if (_haslo)
        {
            Cursor = Cursors.WaitCursor;
            bool ok = _sejf.OtworzHaslem(t);
            Cursor = Cursors.Default;
            if (!ok) { Blad(T("Hasło się nie zgadza.", "Wrong password.")); return; }
            _zapisz();   // nowa koperta konta albo wyzerowany licznik
            _dobrze();
            return;
        }
        switch (_sejf.SprawdzPin(t, _zapisz))
        {
            case WynikPinu.Dobry: _dobrze(); break;
            case WynikPinu.Zly: Blad(T($"Zły PIN. Zostało prób: {_sejf.ZostaloProb}.", $"Wrong PIN. Attempts left: {_sejf.ZostaloProb}.")); break;
            case WynikPinu.BezZapisu:
                _wierszZamiany.Pomijaj(true);
                Ustaw(true);
                Blad(T("Nie udało się zapisać licznika prób, więc PIN teraz nie działa.", "The attempt counter could not be saved, so the PIN does not work right now."));
                break;
            default:
                _wierszZamiany.Pomijaj(true);
                Ustaw(true);
                break;
        }
    }
}

/// <summary>Zaslania caly program do czasu podania PIN-u albo hasla.</summary>
internal sealed class StronaBlokady : Strona
{
    private readonly (Sejf Sejf, Func<bool> Zapisz, Action Dobrze) _d;
    private readonly Karta _karta;
    private readonly Odblokowanie _pole;

    private sealed class Glowa : Control
    {
        public Glowa() => SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        public override Size GetPreferredSize(Size m) => new(S(110), S(110));
        protected override void OnPaint(PaintEventArgs e) => RysujObraz(e.Graphics, Zaba, new Rectangle((Width - Height) / 2, 0, Height, Height));
    }

    public StronaBlokady(Sejf sejf, Func<bool> zapisz, Action dobrze)
    {
        _d = (sejf, zapisz, dobrze);
        _pole = new Odblokowanie(sejf, zapisz, dobrze);
        _karta = new Karta(new Glowa(), new Napis(T("WG-Frog jest zablokowany", "WG-Frog is locked"), 22, 2), _pole) { Odstep = 14, Padding = new Padding(S(24)) };
        Controls.Add(_karta);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (_karta == null) return;
        int w = Math.Min(Width - S(40), S(440)), h = _karta.GetPreferredSize(new Size(w, 0)).Height;
        _karta.SetBounds((Width - w) / 2, Math.Max(S(10), (Height - h) / 2 - S(20)), w, h);
    }

    public override Strona Odtworz() => new StronaBlokady(_d.Sejf, _d.Zapisz, _d.Dobrze);
    public void Fokus() => _pole.Fokus();
}

/// <summary>Male okno w wygladzie programu. Naraz moze byc tylko jedno.</summary>
internal class MaleOkno : Form
{
    private static MaleOkno? _otwarte;
    protected bool Dobrze;

    /// <summary>Blokada uniewaznia zgode, na podstawie ktorej okno otwarto, np. do zmiany hasla.</summary>
    public static void Zamknij() => _otwarte?.Close();

    protected MaleOkno()
    {
        Text = "WG-Frog";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = ShowIcon = ShowInTaskbar = false;
        BackColor = Tafla;
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        Load += (_, _) => PasekTytulu(this);
    }

    protected void Ustaw(Stos tresc)
    {
        tresc.Dock = DockStyle.Fill;
        tresc.Padding = new Padding(S(20), S(20), S(20), S(16));
        Controls.Add(tresc);
        int w = S(440);
        int H() => tresc.GetPreferredSize(new Size(w, 0)).Height;
        ClientSize = new Size(w, H());
        tresc.Layout += (_, _) => { if (H() is int h && h > ClientSize.Height) ClientSize = new Size(w, h); };   // komunikat o bledzie dochodzi pozniej
    }

    protected bool Pokaz(Control? nad)
    {
        if (_otwarte != null) { _otwarte.Activate(); return false; }
        _otwarte = this;
        try
        {
            if (nad?.FindForm() is { Visible: true } f)
            {
                StartPosition = FormStartPosition.CenterParent;
                ShowDialog(f);
            }
            else
            {
                StartPosition = FormStartPosition.CenterScreen;
                ShowInTaskbar = TopMost = true;
                ShowDialog();
            }
            return Dobrze;
        }
        finally { _otwarte = null; }
    }
}

internal sealed class OknoOdblokowania : MaleOkno
{
    internal OknoOdblokowania(Sejf sejf, Func<bool> zapisz, string poCo, bool tylkoHaslo)
    {
        var pole = new Odblokowanie(sejf, zapisz, () => { Dobrze = true; Close(); }, tylkoHaslo, new Przycisk(T("Anuluj", "Cancel"), Close));
        Ustaw(new Stos(new Napis(poCo, 18, 2), pole) { Odstep = 10 });
        Shown += (_, _) => pole.Fokus();
    }

    public static bool Zapytaj(Control? nad, Sejf sejf, Func<bool> zapisz, string poCo, bool tylkoHaslo)
    {
        using var o = new OknoOdblokowania(sejf, zapisz, poCo, tylkoHaslo);
        return o.Pokaz(nad);
    }
}

/// <summary>Wpisanie nowego hasla albo PIN-u (dwa pola) lub hasla do kopii (jedno).</summary>
internal sealed class OknoSekretu : MaleOkno
{
    private readonly Pole _a = new(""), _b = new("");
    private readonly Napis _blad = new("", 13, 0, Uwaga) { Pomin = true };
    private readonly bool _dwaRazy;
    private readonly Func<string, string?> _sprawdz;
    private string _wynik = "";

    /// <param name="sprawdz">Opis bledu albo null.</param>
    internal OknoSekretu(string tytul, string opis, string pole, bool dwaRazy, string przycisk, Func<string, string?> sprawdz)
    {
        (_dwaRazy, _sprawdz) = (dwaRazy, sprawdz);
        foreach (Pole p in new[] { _a, _b })
        {
            p.Wnetrze.UseSystemPasswordChar = true;
            p.Wnetrze.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = e.Handled = true;
                if (p == _a && dwaRazy) _b.Wnetrze.Focus(); else Zatwierdz();
            };
        }
        var pokaz = new PoleWyboru(T("Pokaż wpisywane znaki", "Show typed characters"), false);
        pokaz.CheckedChanged += (_, _) => _a.Wnetrze.UseSystemPasswordChar = _b.Wnetrze.UseSystemPasswordChar = !pokaz.Checked;
        static Stos Podpisz(string n, Pole p)
        {
            p.Wnetrze.AccessibleName = n;
            return new Stos(new Napis(n), p) { Odstep = 5 };
        }
        Control[] pola = dwaRazy ? [Podpisz(pole, _a), Podpisz(T("Powtórz", "Repeat"), _b)] : [Podpisz(pole, _a)];
        Ustaw(new Stos([new Napis(tytul, 18, 2), new Napis(opis, 14, 0, Opis), .. pola, pokaz, _blad,
            new Rzad(new Rozpychacz(), new Przycisk(T("Anuluj", "Cancel"), Close), new Przycisk(przycisk, Zatwierdz, Rodzaj.Glowny))]) { Odstep = 12 });
        Shown += (_, _) => _a.Wnetrze.Focus();
    }

    private void Zatwierdz()
    {
        Cursor = Cursors.WaitCursor;
        string? b = _sprawdz(_a.Wartosc) ?? (_dwaRazy && _a.Wartosc != _b.Wartosc ? T("Oba wpisy muszą być takie same.", "Both entries must match.") : null);
        Cursor = Cursors.Default;
        if (b == null)
        {
            (_wynik, Dobrze) = (_a.Wartosc, true);
            Close();
            return;
        }
        _blad.Ustaw(b);
        _blad.Pomin = false;
        Uklad.Przelicz(_blad);
    }

    /// <summary>Null = rezygnacja.</summary>
    public static string? Zapytaj(Control? nad, string tytul, string opis, string pole, bool dwaRazy, string przycisk, Func<string, string?> sprawdz)
    {
        using var o = new OknoSekretu(tytul, opis, pole, dwaRazy, przycisk, sprawdz);
        return o.Pokaz(nad) ? o._wynik : null;
    }
}
