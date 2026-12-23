// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace FrogVXLAN.Kontrolki;

internal enum Ikona { Komputer, Serwer, Klodka, Most, Haczyk, Zegar, Kreska, Ostrzezenie, Plus, Ustawienia, Ksiezyc, Slonce, Kopiuj, WPrawo, WDol, Gwiazdka }

/// <summary>
/// Kolory, wymiary i czcionki z projektu wygladu (projekt-wygladu\OPIS.md). Wymiary sa w jednostkach 96 DPI i przechodza
/// przez S(). Po zmianie motywu albo skali okno buduje ekrany od nowa, wiec kontrolki czytaja to tylko przy tworzeniu i malowaniu.
/// </summary>
internal static partial class Wyglad
{
    public static bool Ciemny { get; private set; }
    public static float Skala { get; set; } = 1;

    public static Color Tlo, Tafla, Tekst, Opis, Obrys, Akcent, Wybor, Glowny, GlownyNad, Odbior, Linia, Dobrze, DobrzeTlo, Uwaga, UwagaTlo, Tor;

    static Wyglad() => Ustaw(false);

    public static void Ustaw(bool ciemny)
    {
        Ciemny = ciemny;
        (Tlo, Tafla, Tekst, Opis, Obrys) = ciemny ? (K(0x0C1B3C), K(0x152340), K(0xEDF4FF), K(0xB1C2DC), K(0x344563)) : (K(0xF4F7FB), K(0xFFFFFF), K(0x0C1B3C), K(0x53647C), K(0xD8E1EB));
        (Akcent, Wybor, Glowny, GlownyNad) = ciemny ? (K(0x8EBEFF), K(0x203962), K(0x195DBA), K(0x154F9C)) : (K(0x195DBA), K(0xE8F2FF), K(0x1A61BF), K(0x154F9C));
        (Odbior, Linia) = ciemny ? (K(0x69E3F2), K(0x19CDE3)) : (K(0x08758A), K(0x12B5CE));
        (Dobrze, DobrzeTlo, Uwaga, UwagaTlo) = ciemny ? (K(0x79E3B1), K(0x143D37), K(0xFFBA81), K(0x482D21)) : (K(0x116743), K(0xE1F6ED), K(0x994008), K(0xFFF0DF));
        Tor = K(0x627189);
        static Color K(int rgb) => Color.FromArgb(unchecked((int)0xFF000000) | rgb);
    }

    public static int S(float jednostki) => (int)MathF.Round(jednostki * Skala);

    private static readonly Dictionary<(float, int), Font> Czcionki = [];

    /// <param name="waga">0 zwykla, 1 polgruba, 2 gruba, 3 o stalej szerokosci.</param>
    public static Font F(float px, int waga = 0)
    {
        float r = MathF.Round(px * Skala);
        if (!Czcionki.TryGetValue((r, waga), out Font? f))
            Czcionki[(r, waga)] = f = new Font(waga switch { 1 => "Segoe UI Semibold", 3 => "Consolas", _ => "Segoe UI" }, r, waga == 2 ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        return f;
    }

    public const TextFormatFlags Linijka = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
    public const TextFormatFlags Akapit = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak;

    public static Size Zmierz(string t, Font f) => TextRenderer.MeasureText(t, f, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);

    public static void Pisz(Graphics g, string t, Font f, Color k, Rectangle r, TextFormatFlags flagi = Linijka) => TextRenderer.DrawText(g, t, f, r, k, flagi);

    /// <summary>Pisze od lewej i zwraca prawy brzeg tekstu.</summary>
    public static int Pisz(Graphics g, string t, Font f, Color k, int x, int y, int wysokosc, int najwyzej = int.MaxValue)
    {
        int w = Math.Min(Zmierz(t, f).Width, Math.Max(0, najwyzej));
        Pisz(g, t, f, k, new Rectangle(x, y, w, wysokosc));
        return x + w;
    }

    public static GraphicsPath Zaokraglony(RectangleF r, float promien)
    {
        float d = Math.Min(promien * 2, Math.Min(r.Width, r.Height));
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void Prostokat(Graphics g, Rectangle r, float promien, Color? tlo, Color? obrys = null, float grubosc = 1)
    {
        if (r.Width <= 1 || r.Height <= 1) return;
        SmoothingMode stary = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float pol = obrys == null ? 0 : grubosc / 2;
        using GraphicsPath p = Zaokraglony(new RectangleF(r.X + pol - (obrys == null ? 0.5f : 0), r.Y + pol - (obrys == null ? 0.5f : 0), r.Width - 2 * pol - (obrys == null ? 0 : 0.5f), r.Height - 2 * pol - (obrys == null ? 0 : 0.5f)), promien * Skala);
        if (tlo is { } t) using (var b = new SolidBrush(t)) g.FillPath(b, p);
        if (obrys is { } o) using (var pioro = new Pen(o, grubosc)) g.DrawPath(pioro, p);
        g.SmoothingMode = stary;
    }

    /// <summary>Ikony kreskowe 24 x 24 z makiety. S = odcinek, A = wycinek okregu: srodek, promien, kat od, o ile stopni.</summary>
    public static void Rysuj(Graphics g, Ikona i, RectangleF r, Color kolor, float grubosc = 1.9f)
    {
        GraphicsState stan = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TranslateTransform(r.X, r.Y);
        g.ScaleTransform(r.Width / 24, r.Height / 24);
        using var p = new Pen(kolor, grubosc) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        void L(params float[] xy) => g.DrawLines(p, [.. xy.Chunk(2).Select(a => new PointF(a[0], a[1]))]);
        void R(float x, float y, float x2, float y2) => g.DrawRectangle(p, x, y, x2 - x, y2 - y);
        switch (i)
        {
            case Ikona.Komputer: R(3, 4, 21, 16); L(12, 16, 12, 20); L(7, 20, 17, 20); break;
            case Ikona.Serwer: R(3, 3, 21, 10); R(3, 14, 21, 21); L(7, 6.5f, 8, 6.5f); L(7, 17.5f, 8, 17.5f); break;
            case Ikona.Klodka: R(6, 10, 18, 21); L(8, 10, 8, 7); g.DrawArc(p, 8, 3, 8, 8, 180, 180); L(16, 7, 16, 10); L(12, 14, 12, 17); break;
            case Ikona.Most: R(9, 3, 15, 9); L(12, 9, 12, 13); L(5, 16, 5, 13, 19, 13, 19, 16); R(2, 16, 8, 21); R(16, 16, 22, 21); break;
            case Ikona.Haczyk: L(3, 12, 9, 18, 21, 5); break;
            case Ikona.Zegar: g.DrawEllipse(p, 2, 2, 20, 20); L(12, 6, 12, 12, 16, 14); break;
            case Ikona.Kreska: L(5, 12, 19, 12); break;
            case Ikona.Ostrzezenie: g.DrawPolygon(p, [new PointF(12, 2), new PointF(23, 21), new PointF(1, 21)]); L(12, 9, 12, 13); L(12, 17, 12, 17.6f); break;
            case Ikona.Plus: L(4, 12, 20, 12); L(12, 4, 12, 20); break;
            case Ikona.Ustawienia: L(3, 7, 8, 7); L(12, 7, 21, 7); L(3, 17, 13, 17); L(17, 17, 21, 17); R(8, 5, 12, 9); R(13, 15, 17, 19); break;
            case Ikona.Ksiezyc:
                using (var k = new GraphicsPath())
                {
                    k.AddArc(3, 3, 18, 18, 18, 245);
                    k.AddBezier(new PointF(11, 3), new PointF(7.5f, 8), new PointF(13, 17.5f), new PointF(20.6f, 14.8f));
                    k.CloseFigure();
                    g.DrawPath(p, k);
                }
                break;
            case Ikona.Slonce:
                g.DrawEllipse(p, 7.5f, 7.5f, 9, 9);
                for (int a = 0; a < 8; a++)
                {
                    float c = MathF.Cos(a * MathF.PI / 4), s = MathF.Sin(a * MathF.PI / 4);
                    L(12 + 7.8f * c, 12 + 7.8f * s, 12 + 10 * c, 12 + 10 * s);
                }
                break;
            case Ikona.Kopiuj: R(8, 8, 20, 21); L(4, 16, 4, 3, 15, 3); break;
            case Ikona.WPrawo: L(9, 5, 16, 12, 9, 19); break;
            case Ikona.WDol: L(5, 9, 12, 16, 19, 9); break;
            case Ikona.Gwiazdka: g.DrawPolygon(p, Gwiazda); break;
        }
        g.Restore(stan);
    }

    private static readonly PointF[] Gwiazda = [.. Enumerable.Range(0, 10).Select(i =>
    {
        float r = i % 2 == 0 ? 10 : 4.4f, k = (i * 36 - 90) * MathF.PI / 180;
        return new PointF(12 + r * MathF.Cos(k), 12.6f + r * MathF.Sin(k));
    })];

    public static void RysujGwiazdke(Graphics g, RectangleF r, bool pelna)
    {
        Color kolor = pelna ? Ciemny ? Color.FromArgb(0xFF, 0xC0, 0x4D) : Color.FromArgb(0xE0, 0x93, 0x0A) : Tor;
        if (pelna)
        {
            GraphicsState stan = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(r.X, r.Y);
            g.ScaleTransform(r.Width / 24, r.Height / 24);
            using (var b = new SolidBrush(kolor)) g.FillPolygon(b, Gwiazda);
            g.Restore(stan);
        }
        Rysuj(g, Ikona.Gwiazdka, r, kolor);
    }

    /// <summary>Klucze nie trafiaja do historii schowka (Win+V) ani na inne urzadzenia. ExternalException, gdy schowek jest zajety.</summary>
    public static void KopiujTajne(string tekst)
    {
        var d = new DataObject(DataFormats.UnicodeText, tekst);
        foreach (string f in new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" }) d.SetData(f, new MemoryStream(new byte[4]));
        DoSchowka(d);
    }

    /// <summary>Testy podmieniaja, zeby nie ruszac schowka uzytkownika.</summary>
    internal static Action<DataObject> DoSchowka = d => Clipboard.SetDataObject(d, true);

    private static Bitmap? _zaba;
    public static Bitmap Zaba => _zaba ??= Obraz("zaba.png");

    public static Bitmap Obraz(string nazwa)
    {
        using Stream s = typeof(Wyglad).Assembly.GetManifestResourceStream(nazwa)!;
        using var b = new Bitmap(s);
        return new Bitmap(b);   // kopia nie trzyma strumienia
    }

    public static void RysujObraz(Graphics g, Image o, Rectangle r)
    {
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(o, r);
        g.PixelOffsetMode = PixelOffsetMode.Default;
    }

    // Motyw systemowy, ciemny pasek tytulu i paski przewijania. Brak ktorejs funkcji to tylko gorszy wyglad.

    public static bool SystemCiemny()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is 0;
        }
        catch { return false; }
    }

    /// <summary>Uzytkownik moze miec w Windows wylaczone animacje.</summary>
    public static bool Animacje
    {
        get
        {
            int wlaczone = 1;
            return SystemParametersInfo(0x1042, 0, ref wlaczone, 0) == 0 || wlaczone != 0;   // SPI_GETCLIENTAREAANIMATION
        }
    }

    public static void PasekTytulu(Form f)
    {
        try
        {
            int ciemny = Ciemny ? 1 : 0, tlo = ColorTranslator.ToWin32(Tafla), tekst = ColorTranslator.ToWin32(Tekst);
            if (DwmSetWindowAttribute(f.Handle, 20, ref ciemny, 4) != 0) _ = DwmSetWindowAttribute(f.Handle, 19, ref ciemny, 4);
            _ = DwmSetWindowAttribute(f.Handle, 35, ref tlo, 4);   // od Windows 11
            _ = DwmSetWindowAttribute(f.Handle, 36, ref tekst, 4);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }

    public static void PaskiPrzewijania(Control c)
    {
        void Ustaw()
        {
            try
            {
                _ = SetPreferredAppMode(Ciemny ? 2 : 3);
                _ = SetWindowTheme(c.Handle, Ciemny ? "DarkMode_Explorer" : "Explorer", null);
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        }
        if (c.IsHandleCreated) Ustaw();
        c.HandleCreated += (_, _) => Ustaw();
    }

    [LibraryImport("dwmapi.dll")] private static partial int DwmSetWindowAttribute(nint okno, int atrybut, ref int wartosc, int rozmiar);
    [LibraryImport("uxtheme.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int SetWindowTheme(nint okno, string nazwa, string? lista);
    [LibraryImport("uxtheme.dll", EntryPoint = "#135")] private static partial int SetPreferredAppMode(int tryb);
    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")] private static partial int SystemParametersInfo(int co, int parametr, ref int wartosc, int flagi);
}
