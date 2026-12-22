// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using static FrogVXLAN.Kontrolki.Wyglad;

namespace FrogVXLAN.Kontrolki;

/// <summary>Panel bez migania, ktory sam rozklada dzieci i umie powiedziec, ile potrzebuje miejsca.</summary>
internal abstract class Uklad : Panel, IPomijana
{
    public int Odstep = 12;
    public bool Pomin { get; private set; }

    public void Pomijaj(bool pomin)
    {
        if (Pomin == pomin) return;
        Pomin = pomin;
        Visible = !pomin;
        Przelicz(this);
    }

    protected Uklad()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Margin = Padding.Empty;
    }

    /// <summary>Uklada (albo tylko mierzy) dla podanej szerokosci i zwraca potrzebna wysokosc.</summary>
    protected abstract int Rozloz(int szerokosc, int wysokosc, bool ustaw);

    public override Size GetPreferredSize(Size miejsce)
    {
        int w = miejsce.Width is > 0 and < 100_000 ? miejsce.Width : Naturalna();
        return new Size(w, Rozloz(w, 0, false));
    }

    protected virtual int Naturalna() => Controls.Cast<Control>().Select(c => c.GetPreferredSize(Size.Empty).Width).DefaultIfEmpty(0).Max() + Padding.Horizontal;

    protected override void OnLayout(LayoutEventArgs e) => Rozloz(ClientSize.Width, ClientSize.Height, true);

    protected IEnumerable<Control> Dzieci => Controls.Cast<Control>().Where(c => c is not IPomijana { Pomin: true });

    /// <summary>Po zmianie tresci: przelicza wszystkie panele w gore.</summary>
    public static void Przelicz(Control c)
    {
        for (Control? p = c; p != null; p = p.Parent) p.PerformLayout();
    }
}

/// <summary>Visible bywa false tylko dlatego, ze okno jest schowane, wiec uklad pyta o wlasna flage.</summary>
internal interface IPomijana { bool Pomin { get; } }

/// <summary>Jedno pod drugim, na cala szerokosc. Kontrolka z Tag = "reszta" dostaje wolna wysokosc.</summary>
internal class Stos : Uklad
{
    public Stos(params Control[] dzieci) => Controls.AddRange(dzieci);

    protected override int Rozloz(int szerokosc, int wysokosc, bool ustaw)
    {
        int w = szerokosc - Padding.Horizontal, y = Padding.Top, o = S(Odstep);
        Control[] d = [.. Dzieci];
        int[] h = [.. d.Select(c => c.GetPreferredSize(new Size(w, 0)).Height)];
        int razem = h.Sum() + o * Math.Max(0, d.Length - 1) + Padding.Vertical;
        int reszta = Array.FindIndex(d, c => c.Tag is "reszta");
        if (ustaw && reszta >= 0) h[reszta] = Math.Max(h[reszta], h[reszta] + wysokosc - razem);
        for (int i = 0; i < d.Length; y += h[i] + o, i++)
            if (ustaw) d[i].SetBounds(Padding.Left, y, w, h[i]);
        return razem;
    }
}

/// <summary>Obok siebie, wyrownane w pionie. Rozpychacz odsuwa reszte do prawej; gdy brakuje miejsca, wiersz sie zawija.</summary>
internal sealed class Rzad : Uklad
{
    public Rzad(params Control[] dzieci)
    {
        Odstep = 9;
        Controls.AddRange(dzieci);
    }

    protected override int Naturalna()
    {
        Control[] d = [.. Dzieci];
        return d.Sum(c => c.GetPreferredSize(Size.Empty).Width) + S(Odstep) * Math.Max(0, d.Length - 1) + Padding.Horizontal;
    }

    protected override int Rozloz(int szerokosc, int wysokosc, bool ustaw)
    {
        int miejsce = szerokosc - Padding.Horizontal, o = S(Odstep), y = Padding.Top;
        var linia = new List<(Control C, Size R)>();
        var linie = new List<List<(Control C, Size R)>> { linia };
        int zajete = 0;
        foreach (Control c in Dzieci)
        {
            Size r = c.GetPreferredSize(Size.Empty);
            if (r.Width > miejsce) r = new Size(miejsce, c.GetPreferredSize(new Size(miejsce, 0)).Height);
            int min = c is Napis { Skracany: true } ? Math.Min(r.Width, S(70)) : r.Width;
            if (linia.Count > 0 && zajete + o + min > miejsce)
            {
                linie.Add(linia = []);
                zajete = 0;
            }
            zajete += (linia.Count > 0 ? o : 0) + min;
            linia.Add((c, r));
        }
        foreach (List<(Control C, Size R)> l in linie)
        {
            if (l.Count == 0) continue;
            int h = l.Max(x => x.R.Height), wolne = miejsce - l.Sum(x => x.R.Width) - o * (l.Count - 1), x = Padding.Left;
            if (linie.Count == 1 && ustaw) h = Math.Max(h, wysokosc - Padding.Vertical);
            foreach ((Control c, Size r) in l)
            {
                int w = r.Width;
                if (c is Rozpychacz) w = Math.Max(0, wolne);
                else if (wolne < 0 && c is Napis { Skracany: true }) w = Math.Max(S(40), w + wolne);
                if (ustaw) c.SetBounds(x, y + (h - r.Height) / 2, w, r.Height);
                x += w + o;
            }
            y += h + o;
        }
        return y - o + Padding.Bottom;
    }
}

internal sealed class Rozpychacz : Control
{
    public Rozpychacz() => SetStyle(ControlStyles.Selectable, false);
    public override Size GetPreferredSize(Size miejsce) => new(0, 1);
}

/// <summary>Rowne kolumny; w waskim oknie jedna.</summary>
internal sealed class Kolumny : Uklad
{
    public Kolumny(params Control[] dzieci) => Controls.AddRange(dzieci);

    protected override int Rozloz(int szerokosc, int wysokosc, bool ustaw)
    {
        int o = S(Odstep), n = szerokosc < S(420) ? 1 : 2, w = (szerokosc - Padding.Horizontal - o * (n - 1)) / n, y = Padding.Top;
        foreach (Control[] wiersz in Dzieci.Chunk(n))
        {
            int[] h = [.. wiersz.Select(c => c.GetPreferredSize(new Size(w, 0)).Height)];
            for (int i = 0; i < wiersz.Length && ustaw; i++) wiersz[i].SetBounds(Padding.Left + i * (w + o), y + (h.Max() - h[i]), w, h[i]);
            y += h.Max() + o;
        }
        return y - o + Padding.Bottom;
    }
}

/// <summary>Ramka z zaokraglonymi rogami.</summary>
internal class Karta : Stos
{
    public Color? Wypelnienie;
    public bool Obrysowana = true;

    public Karta(params Control[] dzieci) : base(dzieci)
    {
        Padding = new Padding(S(16));
        BackColor = Tafla;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Tlo);
        Prostokat(e.Graphics, ClientRectangle, 12, Wypelnienie ?? BackColor, Obrysowana ? Obrys : null);
    }
}

/// <summary>
/// Jedna kontrolka z przewijaniem w pionie, wysrodkowana, gdy ma ograniczona szerokosc. Wlasny cienki suwak, bo systemowy
/// w ciemnym motywie ma czarne tlo i zabiera miejsce tresci.
/// </summary>
internal class Przewijany : Panel
{
    private readonly int _najszersza;
    private readonly Suwak _suwak;
    private readonly Control _tresc;
    private int _pozycja;

    public Przewijany(Control tresc, int najszersza = 0)
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
        (_najszersza, _tresc) = (najszersza, tresc);
        BackColor = Tlo;
        _suwak = new Suwak(this);
        Controls.Add(_suwak);
        Controls.Add(tresc);
        Sledz(tresc);
    }

    public override Size GetPreferredSize(Size miejsce) => new(miejsce.Width, 0);

    private int Nadmiar => Math.Max(0, _tresc.Height + Padding.Vertical - Height);

    public int Pozycja
    {
        get => _pozycja;
        private set
        {
            int n = Math.Clamp(value, 0, Nadmiar);
            if (n == _pozycja) return;
            _pozycja = n;
            _tresc.Top = Padding.Top - n;
            _suwak.Invalidate();
        }
    }

    public void NaKoniec() => Pozycja = int.MaxValue;

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (_tresc == null) return;
        int w = Width - Padding.Horizontal;
        if (_najszersza > 0) w = Math.Min(w, S(_najszersza));
        int h = _tresc.GetPreferredSize(new Size(w, 0)).Height, s = S(10);
        bool suwak = h + Padding.Vertical > Height;
        if (suwak && Padding.Right < s)
        {
            w = Math.Min(w, Width - Padding.Left - s);
            h = _tresc.GetPreferredSize(new Size(w, 0)).Height;
        }
        _pozycja = Math.Clamp(_pozycja, 0, Math.Max(0, h + Padding.Vertical - Height));
        _tresc.SetBounds(_najszersza > 0 ? Math.Max(Padding.Left, (Width - w) / 2) : Padding.Left, Padding.Top - _pozycja, w, h);
        _suwak.Visible = suwak;
        _suwak.SetBounds(Width - s, 0, s, Height);
        _suwak.Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (Nadmiar == 0) return;
        Pozycja -= e.Delta * S(90) / 120;
        if (e is HandledMouseEventArgs h) h.Handled = true;
    }

    /// <summary>Klawisz Tab moze przejsc do kontrolki, ktorej nie widac.</summary>
    private void Sledz(Control c)
    {
        c.Enter += (_, _) => PokazKontrolke(c);
        c.ControlAdded += (_, e) => Sledz(e.Control!);
        foreach (Control d in c.Controls) Sledz(d);
    }

    /// <summary>Przewija tak, zeby kontrolka byla w calosci widoczna.</summary>
    public void Doprowadz(Control c)
    {
        if (!IsHandleCreated || !c.IsHandleCreated) return;
        Rectangle r = RectangleToClient(c.RectangleToScreen(c.ClientRectangle));
        if (r.Top < 0) Pozycja += r.Top - S(30);
        else if (r.Bottom > Height) Pozycja += r.Bottom - Height + S(30);
    }

    public void NaPoczatek() => Pozycja = 0;

    private void PokazKontrolke(Control c)
    {
        if (c.HasChildren || !IsHandleCreated) return;
        Rectangle r = RectangleToClient(c.RectangleToScreen(c.ClientRectangle));
        if (r.Top < 0) Pozycja += r.Top - S(12);
        else if (r.Bottom > Height && r.Height < Height / 2) Pozycja += r.Bottom - Height + S(12);
    }

    private sealed class Suwak : Control
    {
        private readonly Przewijany _p;
        private bool _nad;
        private int _chwyt = -1;

        public Suwak(Przewijany p)
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            SetStyle(ControlStyles.Selectable, false);
            _p = p;
            Visible = false;
        }

        private Rectangle Uchwyt
        {
            get
            {
                int calosc = Math.Max(1, _p.Height + _p.Nadmiar), h = Math.Max(S(30), Height * _p.Height / calosc);
                return new Rectangle(0, _p.Nadmiar == 0 ? 0 : (int)((long)(Height - h) * _p.Pozycja / _p.Nadmiar), Width, h);
            }
        }

        protected override void OnMouseEnter(EventArgs e) { _nad = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { _nad = false; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { _chwyt = -1; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Rectangle u = Uchwyt;
            if (u.Contains(e.Location)) _chwyt = e.Y - u.Y;
            else _p.Pozycja += e.Y < u.Y ? -_p.Height : _p.Height;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_chwyt < 0 || Height == Uchwyt.Height) return;
            _p.Pozycja = (int)((long)(e.Y - _chwyt) * _p.Nadmiar / (Height - Uchwyt.Height));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(_p.BackColor);
            Rectangle u = Uchwyt;
            int g = S(_nad || _chwyt >= 0 ? 7 : 4);
            Prostokat(e.Graphics, new Rectangle((Width - g) / 2, u.Y + S(2), g, u.Height - S(4)), 4, _nad || _chwyt >= 0 ? Opis : Tor);
        }
    }
}
