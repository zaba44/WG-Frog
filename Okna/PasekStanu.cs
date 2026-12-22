// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Kontrolki;
using FrogVXLAN.Procesy;
using static FrogVXLAN.Kontrolki.Wyglad;

namespace FrogVXLAN.Okna;

/// <summary>Pod naglowkiem, na kazdym ekranie: ile tuneli pracuje, ile ma klopot i ile razem plynie.</summary>
internal sealed class PasekStanu : Panel
{
    private readonly IOkno _okno;
    private readonly Licznik _licznik;
    private readonly Przycisk _rozlacz;

    /// <summary>Caly napis jest przyciskiem, zeby dalo sie w niego wejsc takze klawiatura.</summary>
    private sealed class Licznik : Button
    {
        private bool _nad;
        private (int Pracuje, int Laczy, int Problem, int Razem, string Ruch) _d;

        public Licznik(Action klik)
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
            (Cursor, UseMnemonic) = (Cursors.Hand, false);
            Click += (_, _) => klik();
        }

        public void Ustaw((int, int, int, int, string) d)
        {
            if (d == _d && Text.Length > 0) return;
            _d = d;
            Text = string.Join(", ", Czesci().Select(c => c.Tekst));
            Invalidate();
        }

        private IEnumerable<(string Tekst, Color Kolor, Ikona? Znak, bool Duzy)> Czesci()
        {
            yield return _d.Pracuje > 0 ? (T($"{(Form(_d.Pracuje) == 1 ? "Pracują" : "Pracuje")} {_d.Pracuje} z {_d.Razem}", $"Active: {_d.Pracuje} of {_d.Razem}"), Tekst, Ikona.Haczyk, true) : (T("Żaden tunel nie pracuje", "No active tunnels"), Opis, Ikona.Kreska, true);
            if (_d.Laczy > 0) yield return (T($"łączy się: {_d.Laczy}", $"connecting: {_d.Laczy}"), Akcent, Ikona.Zegar, false);
            if (_d.Problem > 0) yield return (T($"z problemem: {_d.Problem}", $"with problems: {_d.Problem}"), Uwaga, Ikona.Ostrzezenie, false);
            if (_d.Ruch.Length > 0) yield return (_d.Ruch, Opis, null, false);
        }

        /// <summary>1 = "pracuja" (2-4, 22-24…), 0 = "pracuje" (1, 5-21…).</summary>
        private static int Form(int n) => n % 10 is >= 2 and <= 4 && n % 100 is < 12 or > 14 ? 1 : 0;

        protected override void OnMouseEnter(EventArgs e) { _nad = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _nad = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Tafla);
            int x = S(8), b = S(16);
            var czesci = Czesci().ToList();
            int razem = x + czesci.Sum(c => Szerokosc(c)) - S(10);
            if (_nad || Focused && ShowFocusCues) Prostokat(g, new Rectangle(0, S(4), Math.Min(Width, razem), Height - S(8)), 7, _nad ? Wybor : null, Focused && ShowFocusCues ? Akcent : null);
            foreach (var c in czesci)
            {
                if (x >= Width - S(30)) break;
                int tx = x;
                if (c.Znak is { } i)
                {
                    Rysuj(g, i, new RectangleF(x, (Height - b) / 2f, b, b), c.Znak == Ikona.Haczyk ? Dobrze : c.Kolor, c.Duzy ? 3 : 2);
                    tx += b + S(6);
                }
                Pisz(g, c.Tekst, F(c.Duzy ? 15 : 13, c.Duzy ? 2 : 1), c.Kolor, tx, 0, Height, Width - tx);
                x += Szerokosc(c);
            }
        }

        private static int Szerokosc((string Tekst, Color Kolor, Ikona? Znak, bool Duzy) c) =>
            Zmierz(c.Tekst, F(c.Duzy ? 15 : 13, c.Duzy ? 2 : 1)).Width + (c.Znak == null ? 0 : S(22)) + S(18);
    }

    public PasekStanu(IOkno okno, Action pokazWlaczone)
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        _okno = okno;
        BackColor = Tafla;
        _licznik = new Licznik(pokazWlaczone);
        _rozlacz = new Przycisk(T("Rozłącz wszystkie", "Disconnect all"), okno.RozlaczWszystkie, Rodzaj.Filtr) { Visible = false };
        Controls.AddRange([_licznik, _rozlacz]);
        Odswiez();
    }

    public void Odswiez()
    {
        IReadOnlyList<TunelProces> t = _okno.Tunele;
        Visible = t.Count > 0 && !_okno.Zablokowane;
        bool wlaczone = t.Any(x => x.Aktywny);
        double o = t.Where(x => x.Aktywny).Sum(x => x.Pomiar.Teraz.Odbior), w = t.Where(x => x.Aktywny).Sum(x => x.Pomiar.Teraz.Wysylanie);
        _licznik.Ustaw((t.Count(Stany.Pracuje), t.Count(x => x.Widok == Widok.Laczy), t.Count(Stany.Problem), t.Count, wlaczone ? $"↓ {Stany.Bajty(o)}/s   ↑ {Stany.Bajty(w)}/s" : ""));
        if (_rozlacz.Visible == wlaczone) return;
        _rozlacz.Visible = wlaczone;
        PerformLayout();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (_rozlacz == null) return;
        Size r = _rozlacz.GetPreferredSize(Size.Empty);
        _rozlacz.SetBounds(Width - r.Width - S(16), (Height - r.Height) / 2, r.Width, r.Height);
        _licznik.SetBounds(S(8), 0, Width - S(34) - r.Width, Height - 1);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        using var p = new Pen(Obrys);
        e.Graphics.DrawLine(p, 0, Height - 1, Width, Height - 1);
    }
}
