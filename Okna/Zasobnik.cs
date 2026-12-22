// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Runtime.InteropServices;
using FrogVXLAN.Kontrolki;
using FrogVXLAN.Procesy;
using static FrogVXLAN.Kontrolki.Wyglad;

namespace FrogVXLAN.Okna;

/// <summary>Ikona przy zegarze: tunel w kolorze stanu, dymek z przelacznikami i powiadomienia.</summary>
internal sealed partial class Zasobnik : IDisposable
{
    private readonly NotifyIcon _ikona = new();
    private readonly IOkno _okno;
    private readonly Action _pokaz, _zakoncz, _rozlaczWszystkie;
    private readonly Dictionary<TunelProces, Pamiec> _pamiec = [];
    private readonly Icon?[] _obrazy = new Icon?[3];
    private Dymek? _dymek;
    private int _stan = -1;

    // Zaraz po zalogowaniu paska zadan jeszcze nie ma albo nie odpowiada, a NotifyIcon uwaza ikone za dodana mimo bledu.
    private const int Prob = 20, CoIleSekund = 3;
    private readonly System.Windows.Forms.Timer _zegar = new() { Interval = 1000 };
    private readonly Action<string> _dziennik;
    private nint _pasek;
    private int _proby = Prob, _sekundy;
    private bool _ponawiana;
    private (string Tytul, string Tekst, bool Uwaga)? _czeka;

    private sealed class Pamiec
    {
        public bool Potwierdzony, Zgloszony;
        public int Zle;
    }

    public Zasobnik(IOkno okno, Action pokaz, Action rozlaczWszystkie, Action zakoncz, Action<string> dziennik)
    {
        (_okno, _pokaz, _rozlaczWszystkie, _zakoncz, _dziennik) = (okno, pokaz, rozlaczWszystkie, zakoncz, dziennik);
        _ikona.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) _pokaz();
            else if (e.Button == MouseButtons.Right) PokazDymek();
        };
        _ikona.BalloonTipClicked += (_, _) => _pokaz();
        Odswiez(null);
        _pasek = Pasek();
        _ikona.Visible = true;
        _zegar.Tick += (_, _) => PilnujIkony();
        _zegar.Start();
    }

    /// <summary>
    /// Windows oglasza programom, ze powstal pasek zadan, ale do programu administratora ten komunikat domyslnie nie dochodzi.
    /// Bez niego ikona nie wraca po zalogowaniu ani po awarii Eksploratora.
    /// </summary>
    public static void WpuscKomunikatPaska() => _ = ChangeWindowMessageFilter(RegisterWindowMessage("TaskbarCreated"), 1);

    /// <summary>Co sekunde: nowy pasek dostaje ikone, a dopoki Windows jej nie potwierdzi, dodajemy ja ponownie.</summary>
    private void PilnujIkony()
    {
        nint pasek = Pasek();
        if (pasek != _pasek)
        {
            _pasek = pasek;
            if (pasek == 0) return;
            (_proby, _sekundy, _ponawiana) = (Prob, 0, true);
            DodajPonownie();
            return;
        }
        if (pasek == 0 || _proby == 0 || ++_sekundy % CoIleSekund != 0) return;
        if (Potwierdzona())
        {
            _proby = 0;
            if (_ponawiana) _dziennik(T("Pasek zadań pojawił się później niż program. Ikona przy zegarze została dodana.", "The taskbar appeared later than the program. The tray icon was added."));
        }
        else if (--_proby > 0)
        {
            _ponawiana = true;
            DodajPonownie();
            return;
        }
        else _dziennik(T("Windows nie potwierdził ikony przy zegarze.", "Windows did not confirm the tray icon."));
        if (_czeka is { } c) Powiadom(c.Tytul, c.Tekst, c.Uwaga);
        _czeka = null;
    }

    private void DodajPonownie()
    {
        _ikona.Visible = false;
        _ikona.Visible = true;
    }

    /// <summary>Czy pasek naprawde ma nasza ikone. NotifyIcon tego nie mowi, wiec bierzemy z niego okno i numer ikony.</summary>
    private bool Potwierdzona()
    {
        const System.Reflection.BindingFlags Pola = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        if (typeof(NotifyIcon).GetField("_window", Pola)?.GetValue(_ikona) is not NativeWindow okno || typeof(NotifyIcon).GetField("_id", Pola)?.GetValue(_ikona) is not { } id) return true;
        var n = new NumerIkony { Rozmiar = (uint)Marshal.SizeOf<NumerIkony>(), Okno = okno.Handle, Numer = Convert.ToUInt32(id) };
        return Shell_NotifyIconGetRect(in n, out _) >= 0;
    }

    /// <summary>W WinPE i przy zawieszonym Eksploratorze nie ma paska zadan. Schowanego okna nie daloby sie wtedy odzyskac.</summary>
    public static bool Jest => Pasek() != 0;
    private static nint Pasek() => FindWindow("Shell_TrayWnd", null);

    /// <summary>0 = nic nie dziala, 1 = polaczony, 2 = problem.</summary>
    private int Stan()
    {
        if (_okno.Tunele.Any(Stany.Problem)) return 2;
        return _okno.Tunele.Any(Stany.Pracuje) ? 1 : 0;
    }

    /// <param name="u">Null = bez powiadomien.</param>
    public void Odswiez(Ustawienia? u)
    {
        int stan = Stan();
        if (stan != _stan)
        {
            _stan = stan;
            _ikona.Icon = _obrazy[stan] ??= Narysuj(stan);
        }
        TunelProces[] aktywne = [.. _okno.Tunele.Where(t => t.Aktywny)];
        string opis = _okno.Zablokowane ? T($"WG-Frog: zablokowany, włączone tunele: {aktywne.Length}", $"WG-Frog: locked, active tunnels: {aktywne.Length}") : aktywne.Length == 0 ? T("WG-Frog: rozłączony", "WG-Frog: disconnected") : T($"WG-Frog: pracują {_okno.Tunele.Count(Stany.Pracuje)} z {_okno.Tunele.Count}\n", $"WG-Frog: {_okno.Tunele.Count(Stany.Pracuje)} of {_okno.Tunele.Count} active\n") + string.Join("\n", aktywne.Select(t => $"{t.Profil.Nazwa}: {Stany.Opisz(t).Tekst}"));
        if (opis.Length > 120) opis = opis[..119] + "…";   // dluzszy podpis Windows odrzuca
        if (_ikona.Text != opis) _ikona.Text = opis;
        _dymek?.Odswiez();
        if (u != null) foreach (TunelProces t in _okno.Tunele) Pilnuj(t, u);
    }

    /// <summary>
    /// Zerwanie zglaszamy raz, gdy potwierdzony wczesniej tunel od trzech sekund nie dziala, a powrot tylko po zgloszonym zerwaniu.
    /// Wolane co sekunde.
    /// </summary>
    private void Pilnuj(TunelProces t, Ustawienia u)
    {
        if (!_pamiec.TryGetValue(t, out Pamiec? p)) _pamiec[t] = p = new Pamiec();
        string nazwa = _okno.Zablokowane ? T("Tunel", "Tunnel") : t.Profil.Nazwa;   // powiadomienie widzi kazdy przed ekranem
        switch (t.Widok)
        {
            case Widok.Polaczony:
                if (p.Zgloszony && u.PowiadomPowrot) Powiadom(T($"{nazwa}: połączenie wróciło", $"{nazwa}: connection restored"), T("Serwer znowu odpowiada.", "The server is responding again."), false);
                (p.Potwierdzony, p.Zgloszony, p.Zle) = (true, false, 0);
                break;
            case Widok.Rozlaczony or Widok.Rozlacza:
                (p.Potwierdzony, p.Zgloszony, p.Zle) = (false, false, 0);
                break;
            case Widok.NieOdpowiada or Widok.Zawieszony or Widok.Blad when p.Potwierdzony && !p.Zgloszony && ++p.Zle == 3:
                p.Zgloszony = true;
                if (u.PowiadomZerwanie)
                    Powiadom(T($"{nazwa}: połączenie zerwane", $"{nazwa}: connection lost"), t.Widok switch { Widok.Blad => _okno.Zablokowane ? "" : t.Blad, Widok.Zawieszony => T("Proces tunelu się zawiesił, łączę ponownie.", "The tunnel process hung, reconnecting."), _ => T("Serwer nie odpowiada.", "The server is not responding.") }, true);
                break;
        }
    }

    public void Powiadom(string tytul, string tekst, bool uwaga)
    {
        if (_pasek == 0 || _proby > 0) { _czeka ??= (tytul, tekst, uwaga); return; }   // bez ikony powiadomienie by przepadlo
        _ikona.ShowBalloonTip(5000, tytul, tekst.Length == 0 ? " " : tekst.Length > 250 ? tekst[..249] + "…" : tekst, uwaga ? ToolTipIcon.Warning : ToolTipIcon.Info);
    }

    private void PokazDymek()
    {
        _dymek?.Close();
        _dymek = new Dymek(_okno, _pokaz, _rozlaczWszystkie, _zakoncz);
        _dymek.FormClosed += (s, _) => { if (_dymek == s) _dymek = null; };
        Rectangle ekran = Screen.FromPoint(Cursor.Position).WorkingArea;
        _dymek.Location = new Point(Math.Clamp(Cursor.Position.X - _dymek.Width / 2, ekran.Left + S(12), Math.Max(ekran.Left + S(12), ekran.Right - _dymek.Width - S(12))),
            Math.Clamp(Cursor.Position.Y - _dymek.Height - S(12), ekran.Top, Math.Max(ekran.Top, ekran.Bottom - _dymek.Height - S(12))));
        _dymek.Show();
        _dymek.Activate();
    }

    public void ZamknijDymek() => _dymek?.Close();

    private static readonly int[] Rozmiary = [16, 20, 24, 28, 32, 40, 48];

    /// <summary>
    /// Znak programu, nie marki: wszystkie programy z zaba wygladaly przy zegarze tak samo. Rozmiary sa przygotowane osobno,
    /// bo zmniejszanie duzego obrazu w locie rozmywa go przy 16 px.
    /// </summary>
    public static Bitmap Obraz(int stan, int b)
    {
        var o = new Bitmap(b, b);
        using Graphics g = Graphics.FromImage(o);
        using (Bitmap tunel = Wyglad.Obraz($"tunel{(stan == 0 ? "-szary" : "")}-{Rozmiary.FirstOrDefault(r => r >= b, Rozmiary[^1])}.png"))
            RysujObraz(g, tunel, new Rectangle(0, 0, b, b));
        if (stan != 2) return o;
        // Prawy gorny rog, zeby nie zaslonic swiatla w tunelu.
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        float z = b * 0.54f;
        var k = new RectangleF(b - z - 0.5f, 0, z - 0.5f, z - 0.5f);
        using (var obwodka = new SolidBrush(Color.White)) g.FillEllipse(obwodka, k);
        k.Inflate(-b / 18f, -b / 18f);
        using (var tlo = new SolidBrush(Color.FromArgb(0xD9, 0x5A, 0x0B))) g.FillEllipse(tlo, k);
        using var p = new Pen(Color.White, Math.Max(1.4f, b / 12f));
        float x = k.X + k.Width / 2;
        g.DrawLine(p, x, k.Y + k.Height * 0.16f, x, k.Y + k.Height * 0.58f);
        g.DrawLine(p, x, k.Y + k.Height * 0.69f, x, k.Y + k.Height * 0.86f);
        return o;
    }

    private static Icon Narysuj(int stan)
    {
        using Bitmap o = Obraz(stan, SystemInformation.SmallIconSize.Width);
        nint h = o.GetHicon();
        using Icon i = Icon.FromHandle(h);
        var kopia = (Icon)i.Clone();
        _ = DestroyIcon(h);
        return kopia;
    }

    public void Dispose()
    {
        _zegar.Dispose();
        _dymek?.Close();
        _ikona.Visible = false;   // inaczej martwa ikona zostaje do najechania mysza
        _ikona.Dispose();
        foreach (Icon? i in _obrazy) i?.Dispose();
    }

    [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)] private static partial nint FindWindow(string klasa, string? tytul);
    [LibraryImport("user32.dll")] private static partial int DestroyIcon(nint ikona);
    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)] private static partial uint RegisterWindowMessage(string nazwa);
    [LibraryImport("user32.dll")] private static partial int ChangeWindowMessageFilter(uint komunikat, uint co);
    [LibraryImport("shell32.dll")] private static partial int Shell_NotifyIconGetRect(in NumerIkony ikona, out Prostokat gdzie);
    [StructLayout(LayoutKind.Sequential)] private struct NumerIkony { public uint Rozmiar; public nint Okno; public uint Numer; public Guid Guid; }
    [StructLayout(LayoutKind.Sequential)] private struct Prostokat { public int L, T, R, B; }
}

/// <summary>Dymek nad ikona: tunele z przelacznikami. Znika po kliknieciu obok.</summary>
internal sealed class Dymek : Form
{
    private sealed class Wiersz : Control
    {
        private readonly TunelProces _t;
        private readonly Przelacznik _p;
        private string _stan = "";

        public Wiersz(TunelProces t, IOkno okno)
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            _t = t;
            _p = new Przelacznik(T("Tunel ", "Tunnel ") + t.Profil.Nazwa, () => okno.Przelacz(t)) { Podloze = Tafla };
            Controls.Add(_p);
            Odswiez();
        }

        public override Size GetPreferredSize(Size m) => new(m.Width, S(46));

        protected override void OnLayout(LayoutEventArgs e)
        {
            if (_p == null) return;
            Size r = _p.GetPreferredSize(Size.Empty);
            _p.SetBounds(Width - r.Width, (Height - r.Height) / 2, r.Width, r.Height);
        }

        public void Odswiez()
        {
            _p.Enabled = _t.Faza != Faza.Rozlaczanie;
            if (_p.Checked != _t.Aktywny) _p.Checked = _t.Aktywny;
            string s = Stany.Opisz(_t).Tekst;
            if (s == _stan) return;
            _stan = s;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Tafla);
            OpisStanu s = Stany.Opisz(_t);
            int miejsce = _p.Left - S(8), tag = Math.Min(Etykieta.Szerokosc(s.Tekst, 12), miejsce - S(60));
            int k = Pisz(g, _t.Profil.Nazwa, F(14, 1), Tekst, 0, 0, Height - 1, miejsce - tag - S(8));
            Etykieta.Maluj(g, s.Ikona, s.Tekst, s.Kolor, s.Tlo, k + S(8), (Height - S(24)) / 2, S(24), tag, 12);
            using var p = new Pen(Obrys);
            g.DrawLine(p, 0, Height - 1, Width, Height - 1);
        }
    }

    private readonly Stos _wiersze = new() { Odstep = 0 };

    public Dymek(IOkno okno, Action pokaz, Action rozlaczWszystkie, Action zakoncz)
    {
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Tafla;
        KeyPreview = true;
        Text = "WG-Frog";
        // Przy kilkudziesieciu tunelach caly spis jest tu bezuzyteczny: zostaja wlaczone i ulubione.
        TunelProces[] lista = okno.Zablokowane ? [] : okno.Tunele.Count <= 8 ? [.. okno.Tunele]
            : [.. okno.Tunele.Where(t => Stany.Wlaczony(t) || t.Profil.Ulubiony).OrderBy(t => !Stany.Wlaczony(t)).ThenBy(t => t.Profil.Nazwa, StringComparer.CurrentCultureIgnoreCase)];
        foreach (TunelProces t in lista) _wiersze.Controls.Add(new Wiersz(t, okno));
        Control srodek = lista.Length > 0 ? new Przewijany(_wiersze) { BackColor = Tafla, Tag = "reszta" }
            : new Napis(okno.Zablokowane ? T("Program jest zablokowany. Podaj PIN albo hasło w jego oknie.", "The program is locked. Enter the PIN or password in its window.") : T("Nic nie jest włączone. Oznacz tunel gwiazdką na liście, a będzie go można włączyć stąd.", "Nothing is on. Mark a tunnel with a star in the list to turn it on from here."), 14, 0, Opis);
        void Potem(Action co) { Close(); co(); }
        var rozlacz = new Przycisk(T("Rozłącz wszystkie", "Disconnect all"), () => Potem(rozlaczWszystkie)) { Enabled = okno.Tunele.Any(t => t.Aktywny) };
        var tresc = new Stos(new Rzad(new Napis("WG-Frog", 18, 2), new Rozpychacz(), new Napis(T($"Pracują {okno.Tunele.Count(Stany.Pracuje)} z {okno.Tunele.Count}", $"Active: {okno.Tunele.Count(Stany.Pracuje)} of {okno.Tunele.Count}"), 13, 0, Opis)), srodek, rozlacz,
            new Rzad(new Przycisk(okno.Zablokowane ? T("Odblokuj…", "Unlock…") : T("Pokaż okno", "Show window"), () => Potem(pokaz), Rodzaj.Glowny), new Rozpychacz(), new Przycisk(T("Zakończ", "Quit"), () => Potem(zakoncz))))
        { Dock = DockStyle.Fill, Padding = new Padding(S(16)), Odstep = 12 };
        tresc.Paint += (_, e) => { using var p = new Pen(Obrys); e.Graphics.DrawRectangle(p, 0, 0, tresc.Width - 1, tresc.Height - 1); };
        Controls.Add(tresc);
        int wys = Math.Min(lista.Length, 8) * S(46);
        int w = S(366);
        ClientSize = new Size(w, tresc.GetPreferredSize(new Size(w, 0)).Height + wys);   // przewijana lista nie zglasza swojej wysokosci
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        Deactivate += (_, _) => { if (!IsDisposed && IsHandleCreated) BeginInvoke(Close); };
    }

    public void Odswiez()
    {
        foreach (Wiersz w in _wiersze.Controls) w.Odswiez();
    }
}
