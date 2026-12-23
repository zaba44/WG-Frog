// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Drawing.Drawing2D;
using FrogVXLAN.Kontrolki;
using FrogVXLAN.Procesy;
using static FrogVXLAN.Kontrolki.Wyglad;

namespace FrogVXLAN.Okna;

/// <summary>
/// Najwazniejszy widok: czy serwer naprawde odpowiedzial i ktoredy idzie ruch. Pierscien pokazuje wiek uzgodnienia,
/// odcinki drogi ozywaja dopiero po potwierdzeniu.
/// </summary>
internal sealed class KartaPolaczenia : Karta
{
    private const int LiniaY = 126;

    private readonly Przycisk _mikrotik;
    private readonly System.Windows.Forms.Timer _zegar = new() { Interval = 40 };
    private readonly bool _animacje = Animacje;
    private TunelProces? _t;
    private string _narysowane = "";
    private long? _uzgodnienie;
    private long _puls = -1000;

    public KartaPolaczenia(Action mikrotik)
    {
        _mikrotik = new Przycisk("MikroTik…", mikrotik);
        Controls.Add(_mikrotik);
        _zegar.Tick += (_, _) => Animuj();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _zegar.Dispose();
        base.Dispose(disposing);
    }

    private bool ZVxlan => _t?.Profil.Vxlan != null;
    private bool ZWg => _t?.Profil.MaWireGuard ?? true;
    private static Rectangle Znak => new(S(14), S(10), S(84), S(84));
    private Rectangle Linie => new(0, S(LiniaY) - S(7), Width, S(14));

    protected override int Rozloz(int szerokosc, int wysokosc, bool ustaw)
    {
        int h = S(ZVxlan ? 270 : 244);
        if (ustaw && _mikrotik != null)
        {
            Size r = _mikrotik.GetPreferredSize(Size.Empty);
            _mikrotik.Visible = ZVxlan;
            _mikrotik.SetBounds(szerokosc - r.Width - S(16), h - r.Height - S(9), r.Width, r.Height);
        }
        return h;
    }

    public void Ustaw(TunelProces t)
    {
        bool inny = _t != t, mialVxlan = ZVxlan;
        _t = t;
        long? u = t.Widok == Widok.Polaczony ? t.Stan?.Uzgodnienie : null;
        if (!inny && u < _uzgodnienie && _animacje) _puls = Environment.TickCount64;
        _uzgodnienie = u;
        string teraz = string.Join('|', t.Profil.Id, t.Widok, t.Faza, t.Stan?.Uzgodnienie, t.VxlanDziala, t.Stan?.VxlanAdres, t.Stan?.Mtu, t.Stan?.VxlanMtu, t.Stan?.Milczy, t.Stan?.Cisza, t.Blad, t.Profil.Vxlan?.Vni, t.Profil.Most, t.Konce, t.ZaufanaTeraz);
        if (teraz != _narysowane)
        {
            _narysowane = teraz;
            if (mialVxlan != ZVxlan || inny) Uklad.Przelicz(this);
            Invalidate();
        }
        _zegar.Enabled = _animacje && (t.Widok is Widok.Polaczony or Widok.Laczy or Widok.Zawieszony || t.VxlanDziala);
    }

    private void Animuj()
    {
        if (!IsHandleCreated || FindForm() is not { Visible: true } f || f.WindowState == FormWindowState.Minimized) return;
        if (_t?.Widok is Widok.Laczy or Widok.Zawieszony || Environment.TickCount64 - _puls < 750) Invalidate(Znak);
        Invalidate(Linie);
    }

    private (string Tytul, string Opis) Slowa(TunelProces t)
    {
        long? u = t.Stan?.Uzgodnienie;
        return t.Widok switch
        {
            Widok.Polaczony => (T("Połączenie potwierdzone", "Connection confirmed"), T($"Serwer odpowiedział {Stany.Czas(u ?? 0)} temu.", $"The server replied {Stany.Czas(u ?? 0)} ago.")),
            Widok.Bezczynny => (T("Bezczynny", "Idle"), u is { } s ? T($"Bez ruchu nie wiadomo, czy serwer odpowiada. Ostatnia odpowiedź {Stany.Czas(s)} temu.", $"Without traffic it is unknown whether the server responds. Last reply {Stany.Czas(s)} ago.") : T("Tunel jest włączony, ale jeszcze nic przez niego nie szło.", "The tunnel is on, but nothing has gone through it yet.")),
            Widok.Laczy => (T("Łączę…", "Connecting…"), t.Faza == Faza.Polaczony ? T("Karta gotowa. Czekam na odpowiedź serwera.", "The adapter is ready. Waiting for the server to reply.") : T("Zakładam kartę tunelu.", "Creating the tunnel adapter.")),
            Widok.NieOdpowiada when t.Stan is { Milczy.Length: > 0, InneOdpowiadaja: true } m => (T("Jeden z serwerów nie odpowiada", "One of the servers is not responding"), T($"{m.Milczy} milczy od {Stany.Czas(m.Cisza)}. Pozostałe odpowiadają.", $"{m.Milczy} has been silent for {Stany.Czas(m.Cisza)}. The others respond.")),
            Widok.NieOdpowiada => (T("Serwer nie odpowiada", "Server not responding"), (u is { } s2 ? T($"Ostatnia odpowiedź {Stany.Czas(s2)} temu. ", $"Last reply {Stany.Czas(s2)} ago. ") : "") + T("Sprawdź internet, adres serwera i klucze.", "Check the internet connection, server address and keys.")),
            Widok.Zawieszony => (T("Zawiesił się, łączę ponownie", "Hung, reconnecting"), T("Proces tunelu przestał działać. Uruchamiam go od nowa.", "The tunnel process stopped working. Starting it again.")),
            Widok.Rozlacza => (T("Rozłączam…", "Disconnecting…"), T("Zamykam kartę tunelu.", "Closing the tunnel adapter.")),
            Widok.Blad => (T("Nie połączono", "Not connected"), t.Blad),
            Widok.SamVxlan => (T("Sam VXLAN", "VXLAN only"), T("Bez szyfrowania. Poza zaufaną siecią dołącz WireGuard.", "Not encrypted. Add WireGuard outside a trusted network.")),
            _ when t.ZaufanaTeraz.Length > 0 => (T("W zaufanej sieci", "On a trusted network"), T($"Sieć „{t.ZaufanaTeraz}”. Poza nią tunel połączy się sam.", $"Network “{t.ZaufanaTeraz}”. Outside it the tunnel connects automatically.")),
            _ => (T("Rozłączony", "Disconnected"), T("Tunel jest wyłączony.", "The tunnel is off.")),
        };
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_t is not { } t) return;
        Graphics g = e.Graphics;
        Rectangle wycinek = e.ClipRectangle;
        if (wycinek.IntersectsWith(Znak)) RysujZnak(g, t);
        if (wycinek.IntersectsWith(new Rectangle(0, S(94), Width, Height - S(52) - S(94)))) RysujDroge(g, t);
        if (Linie.Contains(wycinek) || Znak.Contains(wycinek)) return;   // sama animacja

        var (tytul, opis) = Slowa(t);
        int x = S(108), w = Width - x - S(16);
        Pisz(g, tytul, F(23, 2), Tekst, new Rectangle(x, S(20), w, S(32)));
        Pisz(g, opis, F(14), Opis, new Rectangle(x, S(53), w, S(41)), Akapit | TextFormatFlags.EndEllipsis);

        int linia = Height - S(52), k = S(16), wys = S(51);
        using (var p = new Pen(Obrys)) g.DrawLine(p, S(16), linia, Width - S(16), linia);
        if (ZWg || t.Stan is { VxlanMtu: > 0 }) k = Pisz(g, Mtu(t), F(13), Tekst, k, linia + 1, wys) + S(12);
        if (ZVxlan)
            Pisz(g, "VXLAN " + (!t.Aktywny ? T("wyłączony", "off") : t.VxlanDziala ? T("działa", "working") : T("czeka na router", "waiting for router")), F(13, 1), Tekst, k, linia + 1, wys, _mikrotik.Left - k - S(8));
    }

    /// <summary>Kazda warstwa ma wlasne MTU, wiec przy liczbie musi byc napisane, czyja jest.</summary>
    internal static string Mtu(TunelProces t)
    {
        List<string> w = [];
        if (t.Stan is { Mtu: > 0 } a) w.Add($"WireGuard {a.Mtu}");
        if (t.Stan is { VxlanMtu: > 0 } b) w.Add($"VXLAN {b.VxlanMtu}");
        return "MTU: " + (w.Count == 0 ? "—" : string.Join(" · ", w));
    }

    private void RysujZnak(Graphics g, TunelProces t)
    {
        OpisStanu s = t.Widok == Widok.Polaczony ? new("", Ikona.Haczyk, Dobrze, DobrzeTlo) : Stany.Opisz(t);
        long teraz = Environment.TickCount64;
        float puls = teraz - _puls < 650 ? 1 + 0.07f * MathF.Sin((teraz - _puls) / 650f * MathF.PI) : 1, b = S(74) * puls;
        var r = new RectangleF(S(18) + (S(74) - b) / 2, S(14) + (S(74) - b) / 2, b, b);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var tlo = new SolidBrush(s.Tlo)) g.FillEllipse(tlo, r);
        float gr = 4 * Skala;
        RectangleF okrag = RectangleF.Inflate(r, -gr / 2, -gr / 2);
        using (var tor = new Pen(Obrys, gr)) g.DrawEllipse(tor, okrag);
        using var pioro = new Pen(s.Kolor, gr) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        if (t.Widok == Widok.Polaczony && t.Stan?.Uzgodnienie is { } u)
            g.DrawArc(pioro, okrag, -90, Math.Max(1, 360f * (1 - (float)u / Ocena.WazneUzgodnienie)));
        else if (t.Widok is Widok.Laczy or Widok.Zawieszony)
            g.DrawArc(pioro, okrag, _animacje ? teraz % 1600 / 1600f * 360 : -90, 90);
        float i = S(35) * puls;
        Ikona ikona = t.Widok == Widok.Zawieszony ? Ikona.Zegar : s.Ikona;
        Rysuj(g, ikona, new RectangleF(r.X + (b - i) / 2, r.Y + (b - i) / 2 - (ikona == Ikona.Ostrzezenie ? 2 * Skala : 0), i, i), s.Kolor, 2.5f);
    }

    private void RysujDroge(Graphics g, TunelProces t)
    {
        bool przygaszone = t.Widok is Widok.NieOdpowiada or Widok.Rozlaczony or Widok.Blad;
        var (adres, serwer) = t.Konce;
        var w = new List<(Ikona I, string Nazwa, string A, string B)> { (Ikona.Komputer, T("Ten komputer", "This computer"), ZWg ? adres : "", "") };
        if (ZWg) w.Add((Ikona.Serwer, T("Serwer", "Server"), serwer.Length > 0 ? serwer : "—", ""));
        if (ZVxlan) w.Add((Ikona.Most, T("Most za VXLAN", "Bridge behind VXLAN"), t.Profil.Most, t is { Aktywny: true, VxlanDziala: true, Stan: { VxlanAdres.Length: > 0 } s } ? s.VxlanAdres : T("brak adresu", "no address")));

        int kol = Math.Min(S(172), (Width - S(24)) / w.Count), lewy = S(12), b = S(38), y = S(LiniaY);
        int[] srodki = [.. w.Select((_, i) => lewy + kol / 2 + (int)((Width - 2L * lewy - kol) * i / Math.Max(1, w.Count - 1)))];
        for (int i = 0; i < w.Count; i++)
        {
            int srodek = srodki[i], ik = S(24);
            Prostokat(g, new Rectangle(srodek - b / 2, y - b / 2, b, b), 11, przygaszone ? Tlo : Wybor);
            Rysuj(g, w[i].I, new RectangleF(srodek - ik / 2f, y - ik / 2f, ik, ik), przygaszone ? Opis : Akcent);
            void Podpis(string tekst, Font f, Color k, int gora) =>
                Pisz(g, tekst, f, k, new Rectangle(srodek - kol / 2, y + b / 2 + S(gora), kol, S(18)), Linijka | TextFormatFlags.HorizontalCenter);
            Podpis(w[i].Nazwa, F(13, 1), przygaszone ? Opis : Tekst, 3);
            Podpis(w[i].A, F(12), Opis, 21);
            Podpis(w[i].B, F(12), Opis, 37);
        }
        for (int i = 0; i + 1 < w.Count; i++)
        {
            bool wg = i == 0 && ZWg;
            Odcinek(g, srodki[i] + b / 2 + S(10), srodki[i + 1] - b / 2 - S(10), y, wg ? "WireGuard" : "VXLAN " + t.Profil.Vxlan!.Vni, wg,
                wg ? t.Widok == Widok.Polaczony : t.VxlanDziala, wg && t.Widok == Widok.NieOdpowiada);
        }
    }

    private void Odcinek(Graphics g, int x1, int x2, int y, string nazwa, bool klodka, bool zywy, bool przerwany)
    {
        if (x2 - x1 < S(10)) return;
        Color k = przerwany ? Uwaga : zywy ? Linia : Opis;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var p = new Pen(k, 4 * Skala))
        {
            if (!zywy) p.DashPattern = [2, 1.2f];
            g.DrawLine(p, x1, y, x2, y);
        }
        if (przerwany)
        {
            int b = S(24), sx = (x1 + x2) / 2;
            using (var tlo = new SolidBrush(BackColor)) g.FillRectangle(tlo, sx - S(18), y - b / 2, S(36), b);
            Rysuj(g, Ikona.Ostrzezenie, new RectangleF(sx - b / 2f, y - b / 2f - Skala, b, b), k);
        }
        if (zywy && _animacje)
        {
            float f = Environment.TickCount64 % 2800 / 2800f, r = 4 * Skala;
            using var tam = new SolidBrush(Odbior);
            using var zpowrotem = new SolidBrush(Akcent);
            g.FillEllipse(tam, x1 + (x2 - x1) * f - r, y - r - Skala, 2 * r, 2 * r);
            g.FillEllipse(zpowrotem, x2 - (x2 - x1) * f - r, y - r + Skala, 2 * r, 2 * r);
        }
        int kl = klodka ? S(14) : 0, po = klodka ? S(4) : 0, w = Zmierz(nazwa, F(12, 1)).Width, x = (x1 + x2 - w - kl - po) / 2, gora = y - S(przerwany ? 34 : 27);
        Color kt = przerwany ? Uwaga : zywy ? Odbior : Opis;
        if (klodka) Rysuj(g, Ikona.Klodka, new RectangleF(x, gora + S(1), kl, kl), kt);
        Pisz(g, nazwa, F(12, 1), kt, new Rectangle(x + kl + po, gora, w, S(17)));
    }
}

/// <summary>Ostrzezenie o pokrywajacych sie sieciach. Polaczenie dziala, wiec to osobny pasek, a nie blad.</summary>
internal sealed class PasekKolizji : Karta
{
    private readonly Napis _tekst;
    private readonly Przycisk _przycisk;

    public PasekKolizji(Action rozwiaz)
    {
        Obrysowana = false;
        Padding = new Padding(S(12), S(6), S(6), S(6));
        Pomijaj(true);
        _tekst = new Napis("", 13, 1, Uwaga) { Skracany = true };
        _przycisk = new Przycisk(T("Rozwiąż", "Resolve"), rozwiaz);
        Controls.Add(new Rzad(_tekst, new Rozpychacz(), _przycisk));
    }

    /// <param name="pokrycie">Pokrycie wybrane przez uzytkownika. Prawdziwa kolizja ma przed nim pierwszenstwo.</param>
    public void Ustaw(string kolizja, string pokrycie)
    {
        bool problem = kolizja.Length > 0;
        Color tlo = problem ? UwagaTlo : Wybor;
        if (BackColor != tlo)
        {
            BackColor = tlo;
            Invalidate(true);
        }
        if (problem || pokrycie.Length > 0)
        {
            _tekst.Ustaw(problem ? T("Sieci się pokrywają · ", "Networks overlap · ") + kolizja : pokrycie, problem ? Uwaga : Tekst);
            _przycisk.Ustaw(problem ? T("Rozwiąż", "Resolve") : T("Zmień wybór", "Change choice"));
        }
        Pomijaj(!problem && pokrycie.Length == 0);
    }
}

/// <summary>Predkosc teraz, suma i wykres z ostatniej minuty.</summary>
internal sealed class KartaRuchu : Karta
{
    private TunelProces? _t;
    private bool _bylAktywny;

    protected override int Rozloz(int szerokosc, int wysokosc, bool ustaw) => S(174);

    public void Ustaw(TunelProces t)
    {
        if (t.Aktywny || _bylAktywny || _t != t) Invalidate();
        (_t, _bylAktywny) = (t, t.Aktywny);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_t is not { } t) return;
        Graphics g = e.Graphics;
        int x = S(16), w = Width - 2 * x;
        string od = t.Aktywny ? Stany.Od(t) : T("Bez sesji", "No session");
        int na = Zmierz(od, F(12)).Width;
        Pisz(g, T("Ruch · ostatnia minuta", "Traffic · last minute"), F(15, 2), Tekst, new Rectangle(x, S(12), w - na - S(8), S(24)));
        Pisz(g, od, F(12), Opis, new Rectangle(x + w - na, S(12), na, S(24)));
        var (odbior, wysylanie) = t.Pomiar.Teraz;
        Kierunek(T("↓ Odebrano", "↓ Received"), t.Stan?.Odebrane ?? 0, odbior, Odbior, x);
        Kierunek(T("↑ Wysłano", "↑ Sent"), t.Stan?.Wyslane ?? 0, wysylanie, Akcent, x + w / 2);

        var r = new Rectangle(x, S(80), w, S(76));
        using (var siatka = new Pen(Obrys))
            foreach (int y in new[] { r.Top, r.Top + r.Height / 2, r.Bottom }) g.DrawLine(siatka, r.Left, y, r.Right, y);
        (double Odbior, double Wysylanie)?[] pr = [.. t.Pomiar.Probki];
        if (pr.Length < 2 || !t.Aktywny) return;   // po rozlaczeniu nie zostaje obraz starej sesji
        double szczyt = Math.Max(1024, pr.Max(p => p is { } v ? Math.Max(v.Odbior, v.Wysylanie) : 0));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Krzywa(v => v.Wysylanie, Akcent);
        Krzywa(v => v.Odbior, Linia);
        string skala = Stany.Bajty(szczyt) + "/s";
        int sw = Zmierz(skala, F(11)).Width;
        Pisz(g, skala, F(11), Opis, new Rectangle(r.Right - sw, r.Top - S(16), sw, S(15)));

        void Kierunek(string opis, long suma, double teraz, Color k, int lewy)
        {
            int p = Pisz(g, t.Aktywny ? $"{(w < S(470) ? opis[..1] : opis)} {Stany.Bajty(suma)}" : $"{opis} —", F(14), k, lewy, S(42), S(22), w / 2 - S(6));
            if (t.Aktywny) Pisz(g, Stany.Bajty(teraz) + "/s", F(14, 2), k, p + S(7), S(42), S(22), lewy + w / 2 - p - S(10));
        }

        void Krzywa(Func<(double Odbior, double Wysylanie), double> co, Color kolor)
        {
            using var p = new Pen(kolor, 2.2f * Skala) { LineJoin = LineJoin.Round };
            var punkty = new List<PointF>();
            void Narysuj()
            {
                if (punkty.Count > 1) g.DrawLines(p, [.. punkty]);
                punkty.Clear();
            }
            for (int i = 0; i < pr.Length; i++)
            {
                if (pr[i] is not { } v) { Narysuj(); continue; }   // przerwa w pomiarze zostaje przerwa
                punkty.Add(new PointF(r.Right - (pr.Length - 1 - i) * r.Width / (float)(Pomiar.Ile - 1), (float)(r.Bottom - co(v) / szczyt * (r.Height - 2 * Skala))));
            }
            Narysuj();
        }
    }
}
