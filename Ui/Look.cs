// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace FrogVXLAN.Ui;

internal enum Glyph { Computer, Server, Padlock, Bridge, Check, Clock, Dash, Warning, Plus, Settings, Moon, Sun, Copy, ChevronRight, ChevronDown, Star }

/// <summary>
/// Colors, sizes and fonts of the visual design. Sizes are in 96 DPI units and go through S().
/// After a theme or scale change the window rebuilds its pages, so controls read this only when created and painted.
/// </summary>
internal static partial class Look
{
    public static bool IsDark { get; private set; }
    public static float DpiScale { get; set; } = 1;

    public static Color Backdrop, Surface, Ink, Muted, Outline, Accent, Highlight, Primary, PrimaryHover, Download, Divider, Good, GoodBackdrop, Warn, WarnBackdrop, Track;

    static Look() => SetTheme(false);

    public static void SetTheme(bool dark)
    {
        IsDark = dark;
        (Backdrop, Surface, Ink, Muted, Outline) = dark ? (K(0x0C1B3C), K(0x152340), K(0xEDF4FF), K(0xB1C2DC), K(0x344563)) : (K(0xF4F7FB), K(0xFFFFFF), K(0x0C1B3C), K(0x53647C), K(0xD8E1EB));
        (Accent, Highlight, Primary, PrimaryHover) = dark ? (K(0x8EBEFF), K(0x203962), K(0x195DBA), K(0x154F9C)) : (K(0x195DBA), K(0xE8F2FF), K(0x1A61BF), K(0x154F9C));
        (Download, Divider) = dark ? (K(0x69E3F2), K(0x19CDE3)) : (K(0x08758A), K(0x12B5CE));
        (Good, GoodBackdrop, Warn, WarnBackdrop) = dark ? (K(0x79E3B1), K(0x143D37), K(0xFFBA81), K(0x482D21)) : (K(0x116743), K(0xE1F6ED), K(0x994008), K(0xFFF0DF));
        Track = K(0x627189);
        static Color K(int rgb) => Color.FromArgb(unchecked((int)0xFF000000) | rgb);
    }

    public static int S(float units) => (int)MathF.Round(units * DpiScale);

    private static readonly Dictionary<(float, int), Font> Fonts = [];

    /// <param name="weight">0 regular, 1 semibold, 2 bold, 3 monospaced.</param>
    public static Font F(float px, int weight = 0)
    {
        float r = MathF.Round(px * DpiScale);
        if (!Fonts.TryGetValue((r, weight), out Font? f))
            Fonts[(r, weight)] = f = new Font(weight switch { 1 => "Segoe UI Semibold", 3 => "Consolas", _ => "Segoe UI" }, r, weight == 2 ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        return f;
    }

    public const TextFormatFlags SingleLine = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
    public const TextFormatFlags WrappedText = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak;

    public static Size MeasureString(string t, Font f) => TextRenderer.MeasureText(t, f, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);

    public static void DrawString(Graphics g, string t, Font f, Color k, Rectangle r, TextFormatFlags flags = SingleLine) => TextRenderer.DrawText(g, t, f, r, k, flags);

    /// <summary>Draws from the left and returns the right edge of the text.</summary>
    public static int DrawString(Graphics g, string t, Font f, Color k, int x, int y, int height, int atMost = int.MaxValue)
    {
        int w = Math.Min(MeasureString(t, f).Width, Math.Max(0, atMost));
        DrawString(g, t, f, k, new Rectangle(x, y, w, height));
        return x + w;
    }

    public static GraphicsPath RoundedPath(RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void DrawBox(Graphics g, Rectangle r, float radius, Color? back, Color? outline = null, float thickness = 1)
    {
        if (r.Width <= 1 || r.Height <= 1) return;
        SmoothingMode old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float half = outline == null ? 0 : thickness / 2;
        using GraphicsPath p = RoundedPath(new RectangleF(r.X + half - (outline == null ? 0.5f : 0), r.Y + half - (outline == null ? 0.5f : 0), r.Width - 2 * half - (outline == null ? 0 : 0.5f), r.Height - 2 * half - (outline == null ? 0 : 0.5f)), radius * DpiScale);
        if (back is { } t) using (var b = new SolidBrush(t)) g.FillPath(b, p);
        if (outline is { } o) using (var pen = new Pen(o, thickness)) g.DrawPath(pen, p);
        g.SmoothingMode = old;
    }

    /// <summary>24 x 24 line icons from the design. L = line, R = rectangle.</summary>
    public static void DrawGlyph(Graphics g, Glyph i, RectangleF r, Color color, float thickness = 1.9f)
    {
        GraphicsState state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TranslateTransform(r.X, r.Y);
        g.ScaleTransform(r.Width / 24, r.Height / 24);
        using var p = new Pen(color, thickness) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        void L(params float[] xy) => g.DrawLines(p, [.. xy.Chunk(2).Select(a => new PointF(a[0], a[1]))]);
        void R(float x, float y, float x2, float y2) => g.DrawRectangle(p, x, y, x2 - x, y2 - y);
        switch (i)
        {
            case Glyph.Computer: R(3, 4, 21, 16); L(12, 16, 12, 20); L(7, 20, 17, 20); break;
            case Glyph.Server: R(3, 3, 21, 10); R(3, 14, 21, 21); L(7, 6.5f, 8, 6.5f); L(7, 17.5f, 8, 17.5f); break;
            case Glyph.Padlock: R(6, 10, 18, 21); L(8, 10, 8, 7); g.DrawArc(p, 8, 3, 8, 8, 180, 180); L(16, 7, 16, 10); L(12, 14, 12, 17); break;
            case Glyph.Bridge: R(9, 3, 15, 9); L(12, 9, 12, 13); L(5, 16, 5, 13, 19, 13, 19, 16); R(2, 16, 8, 21); R(16, 16, 22, 21); break;
            case Glyph.Check: L(3, 12, 9, 18, 21, 5); break;
            case Glyph.Clock: g.DrawEllipse(p, 2, 2, 20, 20); L(12, 6, 12, 12, 16, 14); break;
            case Glyph.Dash: L(5, 12, 19, 12); break;
            case Glyph.Warning: g.DrawPolygon(p, [new PointF(12, 2), new PointF(23, 21), new PointF(1, 21)]); L(12, 9, 12, 13); L(12, 17, 12, 17.6f); break;
            case Glyph.Plus: L(4, 12, 20, 12); L(12, 4, 12, 20); break;
            case Glyph.Settings: L(3, 7, 8, 7); L(12, 7, 21, 7); L(3, 17, 13, 17); L(17, 17, 21, 17); R(8, 5, 12, 9); R(13, 15, 17, 19); break;
            case Glyph.Moon:
                using (var k = new GraphicsPath())
                {
                    k.AddArc(3, 3, 18, 18, 18, 245);
                    k.AddBezier(new PointF(11, 3), new PointF(7.5f, 8), new PointF(13, 17.5f), new PointF(20.6f, 14.8f));
                    k.CloseFigure();
                    g.DrawPath(p, k);
                }
                break;
            case Glyph.Sun:
                g.DrawEllipse(p, 7.5f, 7.5f, 9, 9);
                for (int a = 0; a < 8; a++)
                {
                    float c = MathF.Cos(a * MathF.PI / 4), s = MathF.Sin(a * MathF.PI / 4);
                    L(12 + 7.8f * c, 12 + 7.8f * s, 12 + 10 * c, 12 + 10 * s);
                }
                break;
            case Glyph.Copy: R(8, 8, 20, 21); L(4, 16, 4, 3, 15, 3); break;
            case Glyph.ChevronRight: L(9, 5, 16, 12, 9, 19); break;
            case Glyph.ChevronDown: L(5, 9, 12, 16, 19, 9); break;
            case Glyph.Star: g.DrawPolygon(p, StarPoints); break;
        }
        g.Restore(state);
    }

    private static readonly PointF[] StarPoints = [.. Enumerable.Range(0, 10).Select(i =>
    {
        float r = i % 2 == 0 ? 10 : 4.4f, k = (i * 36 - 90) * MathF.PI / 180;
        return new PointF(12 + r * MathF.Cos(k), 12.6f + r * MathF.Sin(k));
    })];

    public static void DrawStar(Graphics g, RectangleF r, bool filled)
    {
        Color color = filled ? IsDark ? Color.FromArgb(0xFF, 0xC0, 0x4D) : Color.FromArgb(0xE0, 0x93, 0x0A) : Track;
        if (filled)
        {
            GraphicsState state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(r.X, r.Y);
            g.ScaleTransform(r.Width / 24, r.Height / 24);
            using (var b = new SolidBrush(color)) g.FillPolygon(b, StarPoints);
            g.Restore(state);
        }
        DrawGlyph(g, Glyph.Star, r, color);
    }

    /// <summary>Keys do not go to the clipboard history (Win+V) or to other devices. ExternalException when the clipboard is busy.</summary>
    public static void CopySecret(string text)
    {
        var d = new DataObject(DataFormats.UnicodeText, text);
        foreach (string f in new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" }) d.SetData(f, new MemoryStream(new byte[4]));
        ToClipboard(d);
    }

    /// <summary>Replaced in tests, so that they leave the user's clipboard alone.</summary>
    internal static Action<DataObject> ToClipboard = d => Clipboard.SetDataObject(d, true);

    private static Bitmap? _frogImage;
    public static Bitmap FrogImage => _frogImage ??= LoadImage("frog.png");

    public static Bitmap LoadImage(string name)
    {
        using Stream s = typeof(Look).Assembly.GetManifestResourceStream(name)!;
        using var b = new Bitmap(s);
        return new Bitmap(b);   // the copy does not hold the stream
    }

    public static void DrawPicture(Graphics g, Image o, Rectangle r)
    {
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(o, r);
        g.PixelOffsetMode = PixelOffsetMode.Default;
    }

    // System theme, dark title bar and scroll bars. A missing function only means a plainer look.

    public static bool IsSystemDark()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is 0;
        }
        catch { return false; }
    }

    /// <summary>The user may have animations turned off in Windows.</summary>
    public static bool AnimationsOn
    {
        get
        {
            int enabled = 1;
            return SystemParametersInfo(0x1042, 0, ref enabled, 0) == 0 || enabled != 0;   // SPI_GETCLIENTAREAANIMATION
        }
    }

    public static void StyleTitleBar(Form f)
    {
        try
        {
            int dark = IsDark ? 1 : 0, back = ColorTranslator.ToWin32(Surface), text = ColorTranslator.ToWin32(Ink);
            if (DwmSetWindowAttribute(f.Handle, 20, ref dark, 4) != 0) _ = DwmSetWindowAttribute(f.Handle, 19, ref dark, 4);
            _ = DwmSetWindowAttribute(f.Handle, 35, ref back, 4);   // since Windows 11
            _ = DwmSetWindowAttribute(f.Handle, 36, ref text, 4);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }

    public static void StyleScrollBars(Control c)
    {
        void SetTheme()
        {
            try
            {
                _ = SetPreferredAppMode(IsDark ? 2 : 3);
                _ = SetWindowTheme(c.Handle, IsDark ? "DarkMode_Explorer" : "Explorer", null);
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        }
        if (c.IsHandleCreated) SetTheme();
        c.HandleCreated += (_, _) => SetTheme();
    }

    [LibraryImport("dwmapi.dll")] private static partial int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    [LibraryImport("uxtheme.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int SetWindowTheme(nint window, string name, string? list);
    [LibraryImport("uxtheme.dll", EntryPoint = "#135")] private static partial int SetPreferredAppMode(int mode);
    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")] private static partial int SystemParametersInfo(int action, int parameter, ref int value, int flags);
}
