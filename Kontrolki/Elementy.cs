// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using static FrogVXLAN.Kontrolki.Wyglad;

namespace FrogVXLAN.Kontrolki;

internal sealed class Napis : Control, IPomijana
{
    private readonly int _waga;
    private readonly float _px;
    private Color _kolor;

    /// <summary>Jedna linia z wielokropkiem zamiast zawijania.</summary>
    public bool Skracany;
    private bool _pomin;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Pomin
    {
        get => _pomin;
        set { if (_pomin == value) return; _pomin = value; Visible = !value; Uklad.Przelicz(this); }
    }

    public Napis(string tekst, float px = 14, int waga = 0, Color? kolor = null)
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        (_px, _waga, _kolor) = (px, waga, kolor ?? Tekst);
        Text = tekst;
        AccessibleRole = AccessibleRole.StaticText;
    }

    public void Ustaw(string tekst, Color? kolor = null)
    {
        if (kolor is { } k && k != _kolor) { _kolor = k; Invalidate(); }
        if (Text == tekst) return;
        Text = tekst;
        Invalidate();
        Uklad.Przelicz(this);
    }

    public override Size GetPreferredSize(Size miejsce)
    {
        Size r = Zmierz(Text.Length == 0 ? " " : Text, F(_px, _waga));
        if (Skracany || miejsce.Width <= 0 || r.Width <= miejsce.Width && !Text.Contains('\n')) return r;
        return TextRenderer.MeasureText(Text, F(_px, _waga), new Size(miejsce.Width, int.MaxValue), Akapit);
    }

    protected override void OnPaint(PaintEventArgs e) => Pisz(e.Graphics, Text, F(_px, _waga), _kolor, ClientRectangle, Skracany ? Linijka : Akapit);
}

internal enum Rodzaj { Zwykly, Glowny, Plaski, Wsparcie, Filtr }

/// <summary>Zwykly przycisk Windows (klawiatura, czytniki ekranu), tylko sam sie maluje.</summary>
internal sealed class Przycisk : Button
{
    private readonly Rodzaj _rodzaj;
    private Ikona? _ikona;
    private bool _nad, _wybrany;

    public Przycisk(string tekst, Action klik, Rodzaj rodzaj = Rodzaj.Zwykly, Ikona? ikona = null)
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
        (_rodzaj, _ikona) = (rodzaj, ikona);
        Text = tekst;
        UseMnemonic = false;
        Cursor = Cursors.Hand;
        Click += (_, _) => klik();
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Wybrany
    {
        set
        {
            if (_wybrany == value) return;
            _wybrany = value;
            if (_rodzaj == Rodzaj.Filtr) AccessibleDescription = value ? "wybrany" : "";
            Invalidate();
        }
    }

    public void Ustaw(string tekst)
    {
        if (Text == tekst) return;
        Text = tekst;
        Uklad.Przelicz(this);
    }

    private Font Czcionka => F(_rodzaj == Rodzaj.Filtr ? 13 : 14, 1);

    public override Size GetPreferredSize(Size miejsce)
    {
        int tekst = Text.Length == 0 ? 0 : Zmierz(Text, Czcionka).Width, ikona = _ikona == null ? 0 : S(18) + (tekst > 0 ? S(8) : 0);
        return new Size(tekst + ikona + 2 * S(_rodzaj switch { Rodzaj.Plaski => 7, Rodzaj.Filtr => 9, _ => 12 }), S(_rodzaj == Rodzaj.Filtr ? 28 : 34));
    }

    protected override void OnMouseEnter(EventArgs e) { _nad = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _nad = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnEnabledChanged(EventArgs e) { _nad = false; Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Tlo);
        bool nad = _nad && Enabled;
        (Color? tlo, Color? obrys, Color tekst) = _rodzaj switch
        {
            Rodzaj.Glowny => ((Color?)(nad ? GlownyNad : Glowny), (Color?)null, Color.White),
            Rodzaj.Plaski => (nad ? Wybor : null, null, nad || _wybrany ? Akcent : Tekst),
            Rodzaj.Wsparcie => (nad ? Color.FromArgb(0x11, 0x67, 0x43) : DobrzeTlo, null, nad ? Color.White : Dobrze),
            Rodzaj.Filtr => (_wybrany || nad ? Wybor : Tafla, _wybrany ? Akcent : Obrys, _wybrany || nad ? Akcent : Opis),
            _ => (nad ? Wybor : Tafla, Obrys, nad ? Akcent : Tekst),
        };
        if (!Enabled)
        {
            tekst = Opis;
            if (_rodzaj == Rodzaj.Glowny) (tlo, obrys) = (Tlo, Obrys);
        }
        if (Focused && ShowFocusCues) obrys = Akcent;
        Prostokat(g, ClientRectangle, 7, tlo, obrys, Focused && ShowFocusCues ? 2 * Skala : 1);
        int szer = Text.Length == 0 ? 0 : Zmierz(Text, Czcionka).Width, ik = _ikona == null ? 0 : S(18), odstep = ik > 0 && szer > 0 ? S(8) : 0;
        int x = (Width - szer - ik - odstep) / 2;
        if (_ikona is { } i) Rysuj(g, i, new RectangleF(x, (Height - ik) / 2f, ik, ik), tekst);
        if (szer > 0) Pisz(g, Text, Czcionka, tekst, new Rectangle(x + ik + odstep, 0, Math.Min(szer, Width - x - ik - odstep), Height));
    }
}

/// <summary>Wspolny rysunek pola wyboru i opcji.</summary>
file static class Znacznik
{
    public static Size Rozmiar(string t, Size miejsce)
    {
        int lewo = S(25), szer = miejsce.Width > lewo ? miejsce.Width - lewo : int.MaxValue;
        Size r = TextRenderer.MeasureText(t, F(14), new Size(szer, int.MaxValue), Akapit);
        return new Size(r.Width + lewo, Math.Max(r.Height, S(22)));
    }

    public static void Maluj(Graphics g, ButtonBase c, bool zaznaczone, bool okragle, bool fokus)
    {
        g.Clear(c.Parent?.BackColor ?? Tlo);
        int b = S(16), linia = Zmierz("X", F(14)).Height, wys = Math.Max(linia, S(22));
        var r = new Rectangle(0, (wys - b) / 2, b, b);
        float promien = okragle ? 8 : 4;
        Color tlo = zaznaczone ? c.Enabled ? Glowny : Tor : Tafla;
        Prostokat(g, r, promien, tlo, fokus ? Akcent : zaznaczone ? tlo : Opis, fokus ? 2 * Skala : 1);
        if (zaznaczone && okragle)
        {
            int k = S(7);
            Prostokat(g, new Rectangle(r.X + (b - k) / 2, r.Y + (b - k) / 2, k, k), 4, Color.White);
        }
        else if (zaznaczone) Rysuj(g, Ikona.Haczyk, new RectangleF(r.X + b * 0.2f, r.Y + b * 0.2f, b * 0.6f, b * 0.6f), Color.White, 4);
        Pisz(g, c.Text, F(14), c.Enabled ? Tekst : Opis, new Rectangle(S(25), Math.Max(0, (wys - linia) / 2), c.Width - S(25), c.Height), Akapit);
    }
}

internal sealed class PoleWyboru : CheckBox
{
    public PoleWyboru(string tekst, bool zaznaczone)
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
        (Text, Checked, Cursor, UseMnemonic) = (tekst, zaznaczone, Cursors.Hand, false);
    }

    public override Size GetPreferredSize(Size miejsce) => Znacznik.Rozmiar(Text, miejsce);
    protected override void OnPaint(PaintEventArgs e) => Znacznik.Maluj(e.Graphics, this, Checked, false, Focused && ShowFocusCues);
}

internal sealed class Opcja : RadioButton
{
    public Opcja(string tekst, bool zaznaczone = false)
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
        (Text, Checked, Cursor, UseMnemonic) = (tekst, zaznaczone, Cursors.Hand, false);
    }

    public override Size GetPreferredSize(Size miejsce) => Znacznik.Rozmiar(Text, miejsce);
    protected override void OnPaint(PaintEventArgs e) => Znacznik.Maluj(e.Graphics, this, Checked, true, Focused && ShowFocusCues);
}

/// <summary>Przelacznik tunelu. Sam nie zmienia polozenia: pokazuje stan, o ktorym decyduje okno.</summary>
internal sealed class Przelacznik : CheckBox
{
    public Przelacznik(string opis, Action klik)
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque, true);
        (AutoCheck, AccessibleName, Cursor) = (false, opis, Cursors.Hand);
        Click += (_, _) => klik();
    }

    public Color Podloze;
    public override Size GetPreferredSize(Size miejsce) => new(S(38), S(22));

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Podloze);
        Prostokat(g, ClientRectangle, 11, Checked ? Glowny : Tor, Focused && ShowFocusCues ? Akcent : null, 2 * Skala);
        int k = Height - 2 * S(3);
        Prostokat(g, new Rectangle(Checked ? Width - k - S(3) : S(3), S(3), k, k), 11, Color.White);
    }
}

/// <summary>Pole tekstowe w zaokraglonej ramce. Srodek to zwykly TextBox, wiec dziala zaznaczanie, schowek i edytory znakow.</summary>
internal sealed class Pole : Panel
{
    private readonly int _linie;
    private readonly string _podpowiedz;
    private bool _pasekCzeka;
    public readonly TextBox Wnetrze;

    /// <summary>W polu sa klucze, wiec tekst skopiowany z klawiatury albo z menu tez omija historie schowka.</summary>
    public bool Tajne;

    /// <param name="linie">0 = jedna linia do wpisywania, wiecej = pole wielowierszowe o tylu liniach.</param>
    public Pole(string tekst, int linie = 0, bool tylkoOdczyt = false, string podpowiedz = "")
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        (_linie, _podpowiedz) = (linie, podpowiedz);
        Cursor = Cursors.IBeam;
        Wnetrze = new Wejscie(this)
        {
            BorderStyle = BorderStyle.None, Multiline = linie > 0, ReadOnly = tylkoOdczyt, WordWrap = true, AcceptsReturn = linie > 0, MaxLength = 0,
            Font = linie > 0 ? F(13, 3) : F(14), ForeColor = Tekst, BackColor = linie > 0 ? Tlo : Tafla, Text = tekst,
        };
        if (linie > 0)
        {
            PaskiPrzewijania(Wnetrze);
            Wnetrze.TextChanged += (_, _) => PokazPasek();
            Wnetrze.HandleCreated += (_, _) => { _pasekCzeka = false; PokazPasek(); };
        }
        BackColor = Wnetrze.BackColor;
        Controls.Add(Wnetrze);
        Wnetrze.GotFocus += (_, _) => Invalidate();
        Wnetrze.LostFocus += (_, _) => Invalidate();
        Click += (_, _) => Wnetrze.Focus();
    }

    /// <summary>Podpowiedz rysowana recznie: systemowa nie ma koloru, wiec w ciemnym motywie jest nieczytelna.</summary>
    private sealed class Wejscie(Pole pole) : TextBox
    {
        protected override void WndProc(ref Message m)
        {
            const int WM_CUT = 0x300, WM_COPY = 0x301;   // tu trafiaja Ctrl+C, Ctrl+X, Ctrl+Insert, Shift+Delete i menu pod prawym przyciskiem
            if (pole.Tajne && (m.Msg is WM_CUT or WM_COPY))
            {
                if (SelectionLength == 0) return;
                try { KopiujTajne(SelectedText); }
                catch (System.Runtime.InteropServices.ExternalException) { System.Media.SystemSounds.Beep.Play(); return; }   // schowek zajety: nic nie znika z pola
                if (m.Msg == WM_CUT && !ReadOnly) Paste("");   // tak dziala cofanie Ctrl+Z
                return;
            }
            base.WndProc(ref m);
            if (m.Msg != 0x000F || TextLength > 0 || pole._podpowiedz.Length == 0) return;
            using Graphics g = Graphics.FromHwnd(Handle);
            Pisz(g, pole._podpowiedz, Font, Opis, ClientRectangle, Akapit);
        }

        protected override bool ProcessCmdKey(ref Message m, Keys k)
        {
            if (k == (Keys.Control | Keys.A)) { SelectAll(); return true; }
            return base.ProcessCmdKey(ref m, k);
        }
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Wartosc { get => Wnetrze.Text; set => Wnetrze.Text = value; }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        BackColor = Wnetrze.BackColor = Enabled && _linie == 0 ? Tafla : Tlo;
        Invalidate();
    }

    /// <summary>
    /// Pasek przewijania tylko wtedy, gdy tekst sie nie miesci. Z opoznieniem, bo zmiana paska tworzy pole od nowa, a wywolana
    /// w trakcie jego tworzenia konczy sie wyjatkiem (powrot na liste z rozwinietymi szczegolami zamykal program).
    /// </summary>
    private void PokazPasek()
    {
        if (_linie == 0 || _pasekCzeka || !Wnetrze.IsHandleCreated) return;
        _pasekCzeka = true;
        Wnetrze.BeginInvoke(() =>
        {
            _pasekCzeka = false;
            if (!Wnetrze.IsHandleCreated) return;
            ScrollBars s = Wnetrze.GetLineFromCharIndex(Wnetrze.TextLength) + 1 > Wnetrze.Height / Wnetrze.Font.Height ? ScrollBars.Vertical : ScrollBars.None;
            if (Wnetrze.ScrollBars != s) Wnetrze.ScrollBars = s;
        });
    }

    public override Size GetPreferredSize(Size miejsce) => new(miejsce.Width > 0 ? miejsce.Width : S(160), _linie == 0 ? S(36) : Wnetrze.Font.Height * _linie + S(22));

    protected override void OnLayout(LayoutEventArgs e)
    {
        int x = S(12), h = _linie == 0 ? Wnetrze.PreferredHeight : Height - S(16);
        Wnetrze.SetBounds(x, _linie == 0 ? (Height - h) / 2 : S(8), Width - x - S(_linie == 0 ? 12 : 5), h);
        PokazPasek();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Tlo);
        bool f = Wnetrze.Focused && !Wnetrze.ReadOnly;
        Prostokat(e.Graphics, ClientRectangle, 7, BackColor, f ? Akcent : Obrys, f ? 2 * Skala : 1);
    }
}

/// <summary>Kolorowa etykieta stanu: ikona i tekst, wiec kolor nie jest jedyna informacja.</summary>
internal static class Etykieta
{
    public static int Szerokosc(string tekst, float px = 13) => Zmierz(tekst, F(px, 1)).Width + S(18 + 5 + 12);

    public static int Maluj(Graphics g, Ikona i, string tekst, Color kolor, Color tlo, int x, int y, int wysokosc, int najwyzej, float px = 13)
    {
        int w = Math.Min(Szerokosc(tekst, px), najwyzej), b = S(16);
        Prostokat(g, new Rectangle(x, y, w, wysokosc), 6, tlo);
        Rysuj(g, i, new RectangleF(x + S(6), y + (wysokosc - b) / 2f, b, b), kolor);
        Pisz(g, tekst, F(px, 1), kolor, new Rectangle(x + S(6) + b + S(5), y, w - b - S(17), wysokosc));
        return x + w;
    }
}
