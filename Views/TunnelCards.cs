// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Drawing.Drawing2D;
using FrogVXLAN.Ui;
using FrogVXLAN.Processes;
using static FrogVXLAN.Ui.Look;

namespace FrogVXLAN.Views;

/// <summary>
/// The most important view: whether the server really replied and which way the traffic goes. The ring shows the age of the handshake,
/// and the path segments come alive only after a confirmation.
/// </summary>
internal sealed class ConnectionCard : Card
{
    private const int LineY = 126;

    private readonly ActionButton _mikroTik;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 40 };
    private readonly bool _animations = AnimationsOn;
    private TunnelProcess? _t;
    private string _drawnKey = "";
    private long? _handshake;
    private long _pulse = -1000;

    public ConnectionCard(Action onMikroTik)
    {
        _mikroTik = new ActionButton("MikroTik…", onMikroTik);
        Controls.Add(_mikroTik);
        _timer.Tick += (_, _) => UpdateAnimation();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }

    private bool HasVxlan => _t?.Profile.Vxlan != null;
    private bool HasWireGuard => _t?.Profile.HasWireGuard ?? true;
    private static Rectangle IconBounds => new(S(14), S(10), S(84), S(84));
    private Rectangle LineBounds => new(0, S(LineY) - S(7), Width, S(14));

    protected override int Arrange(int width, int height, bool apply)
    {
        int h = S(HasVxlan ? 270 : 244);
        if (apply && _mikroTik != null)
        {
            Size r = _mikroTik.GetPreferredSize(Size.Empty);
            _mikroTik.Visible = HasVxlan;
            _mikroTik.SetBounds(width - r.Width - S(16), h - r.Height - S(9), r.Width, r.Height);
        }
        return h;
    }

    public void SetTunnel(TunnelProcess t)
    {
        bool other = _t != t, hadVxlan = HasVxlan;
        _t = t;
        long? u = t.View == TunnelView.Connected ? t.State?.SecondsSinceHandshake : null;
        if (!other && u < _handshake && _animations) _pulse = Environment.TickCount64;
        _handshake = u;
        string key = string.Join('|', t.Profile.Id, t.View, t.Phase, t.State?.SecondsSinceHandshake, t.VxlanWorks, t.State?.VxlanAddress, t.State?.Mtu, t.State?.VxlanMtu, t.State?.SilentServer, t.State?.SilentSeconds, t.Error, t.Profile.Vxlan?.Vni, t.Profile.Bridge, t.Endpoints, t.TrustedNow);
        if (key != _drawnKey)
        {
            _drawnKey = key;
            if (hadVxlan != HasVxlan || other) LayoutPanel.Relayout(this);
            Invalidate();
        }
        _timer.Enabled = _animations && (t.View is TunnelView.Connected or TunnelView.Connecting or TunnelView.Hung || t.VxlanWorks);
    }

    private void UpdateAnimation()
    {
        if (!IsHandleCreated || FindForm() is not { Visible: true } f || f.WindowState == FormWindowState.Minimized) return;
        if (_t?.View is TunnelView.Connecting or TunnelView.Hung || Environment.TickCount64 - _pulse < 750) Invalidate(IconBounds);
        Invalidate(LineBounds);
    }

    private (string Title, string Description) Wording(TunnelProcess t)
    {
        long? u = t.State?.SecondsSinceHandshake;
        return t.View switch
        {
            TunnelView.Connected => (T("Połączenie potwierdzone", "Connection confirmed"), T($"Serwer odpowiedział {StateTexts.Duration(u ?? 0)} temu.", $"The server replied {StateTexts.Duration(u ?? 0)} ago.")),
            TunnelView.Idle => (T("Bezczynny", "Idle"), u is { } s ? T($"Bez ruchu nie wiadomo, czy serwer odpowiada. Ostatnia odpowiedź {StateTexts.Duration(s)} temu.", $"Without traffic it is unknown whether the server responds. Last reply {StateTexts.Duration(s)} ago.") : T("Tunel jest włączony, ale jeszcze nic przez niego nie szło.", "The tunnel is on, but nothing has gone through it yet.")),
            TunnelView.Connecting => (T("Łączę…", "Connecting…"), t.Phase == TunnelPhase.Running ? T("Karta gotowa. Czekam na odpowiedź serwera.", "The adapter is ready. Waiting for the server to reply.") : T("Zakładam kartę tunelu.", "Creating the tunnel adapter.")),
            TunnelView.NotResponding when t.State is { SilentServer.Length: > 0, AnotherPeerReplies: true } m => (T("Jeden z serwerów nie odpowiada", "One of the servers is not responding"), T($"{m.SilentServer} milczy od {StateTexts.Duration(m.SilentSeconds)}. Połączenie z innym serwerem działa.", $"{m.SilentServer} has been silent for {StateTexts.Duration(m.SilentSeconds)}. The connection to another server works.")),
            TunnelView.NotResponding => (T("Serwer nie odpowiada", "Server not responding"), (u is { } s2 ? T($"Ostatnia odpowiedź {StateTexts.Duration(s2)} temu. ", $"Last reply {StateTexts.Duration(s2)} ago. ") : "") + T("Sprawdź internet, adres serwera i klucze.", "Check the internet connection, server address and keys.")),
            TunnelView.Hung => (T("Zawiesił się, łączę ponownie", "Hung, reconnecting"), T("Proces tunelu przestał działać. Uruchamiam go od nowa.", "The tunnel process stopped working. Starting it again.")),
            TunnelView.Disconnecting => (T("Rozłączam…", "Disconnecting…"), T("Zamykam kartę tunelu.", "Closing the tunnel adapter.")),
            TunnelView.Error => (T("Nie połączono", "Not connected"), t.Error),
            TunnelView.VxlanOnly => (T("Sam VXLAN", "VXLAN only"), T("Bez szyfrowania. Poza zaufaną siecią dołącz WireGuard.", "Not encrypted. Add WireGuard outside a trusted network.")),
            _ when t.TrustedNow.Length > 0 => (T("W zaufanej sieci", "On a trusted network"), T($"Sieć „{t.TrustedNow}”. Poza nią tunel połączy się sam.", $"Network “{t.TrustedNow}”. Outside it the tunnel connects automatically.")),
            _ => (T("Rozłączony", "Disconnected"), T("Tunel jest wyłączony.", "The tunnel is off.")),
        };
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_t is not { } t) return;
        Graphics g = e.Graphics;
        Rectangle clip = e.ClipRectangle;
        if (clip.IntersectsWith(IconBounds)) DrawIcon(g, t);
        if (clip.IntersectsWith(new Rectangle(0, S(94), Width, Height - S(52) - S(94)))) DrawPath(g, t);
        if (LineBounds.Contains(clip) || IconBounds.Contains(clip)) return;   // animation only

        var (title, description) = Wording(t);
        int x = S(108), w = Width - x - S(16);
        DrawString(g, title, F(23, 2), Ink, new Rectangle(x, S(20), w, S(32)));
        DrawString(g, description, F(14), Muted, new Rectangle(x, S(53), w, S(41)), WrappedText | TextFormatFlags.EndEllipsis);

        int line = Height - S(52), k = S(16), height = S(51);
        using (var p = new Pen(Outline)) g.DrawLine(p, S(16), line, Width - S(16), line);
        if (HasWireGuard || t.State is { VxlanMtu: > 0 }) k = DrawString(g, MtuText(t), F(13), Ink, k, line + 1, height) + S(12);
        if (HasVxlan)
            DrawString(g, "VXLAN " + (!t.IsActive ? T("wyłączony", "off") : t.VxlanWorks ? T("działa", "working") : T("czeka na router", "waiting for router")), F(13, 1), Ink, k, line + 1, height, _mikroTik.Left - k - S(8));
    }

    /// <summary>Every layer has its own MTU, so the number must say whose it is.</summary>
    internal static string MtuText(TunnelProcess t)
    {
        List<string> w = [];
        if (t.State is { Mtu: > 0 } a) w.Add($"WireGuard {a.Mtu}");
        if (t.State is { VxlanMtu: > 0 } b) w.Add($"VXLAN {b.VxlanMtu}");
        return "MTU: " + (w.Count == 0 ? "—" : string.Join(" · ", w));
    }

    private void DrawIcon(Graphics g, TunnelProcess t)
    {
        StateDescription s = t.View == TunnelView.Connected ? new("", Glyph.Check, Good, GoodBackdrop) : StateTexts.Describe(t);
        long now = Environment.TickCount64;
        float pulse = now - _pulse < 650 ? 1 + 0.07f * MathF.Sin((now - _pulse) / 650f * MathF.PI) : 1, b = S(74) * pulse;
        var r = new RectangleF(S(18) + (S(74) - b) / 2, S(14) + (S(74) - b) / 2, b, b);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var back = new SolidBrush(s.Backdrop)) g.FillEllipse(back, r);
        float lineWidth = 4 * DpiScale;
        RectangleF circle = RectangleF.Inflate(r, -lineWidth / 2, -lineWidth / 2);
        using (var track = new Pen(Outline, lineWidth)) g.DrawEllipse(track, circle);
        using var pen = new Pen(s.Color, lineWidth) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        if (t.View == TunnelView.Connected && t.State?.SecondsSinceHandshake is { } u)
            g.DrawArc(pen, circle, -90, Math.Max(1, 360f * (1 - (float)u / TunnelAssessment.RecentHandshakeSeconds)));
        else if (t.View is TunnelView.Connecting or TunnelView.Hung)
            g.DrawArc(pen, circle, _animations ? now % 1600 / 1600f * 360 : -90, 90);
        float i = S(35) * pulse;
        Glyph icon = t.View == TunnelView.Hung ? Glyph.Clock : s.Icon;
        DrawGlyph(g, icon, new RectangleF(r.X + (b - i) / 2, r.Y + (b - i) / 2 - (icon == Glyph.Warning ? 2 * DpiScale : 0), i, i), s.Color, 2.5f);
    }

    private void DrawPath(Graphics g, TunnelProcess t)
    {
        bool dimmed = t.View is TunnelView.NotResponding or TunnelView.Disconnected or TunnelView.Error;
        var (address, server) = t.Endpoints;
        var w = new List<(Glyph I, string Name, string A, string B)> { (Glyph.Computer, T("Ten komputer", "This computer"), HasWireGuard ? address : "", "") };
        if (HasWireGuard) w.Add((Glyph.Server, T("Serwer", "Server"), server.Length > 0 ? server : "—", ""));
        if (HasVxlan) w.Add((Glyph.Bridge, T("Most za VXLAN", "Bridge behind VXLAN"), t.Profile.Bridge, t is { IsActive: true, VxlanWorks: true, State: { VxlanAddress.Length: > 0 } s } ? s.VxlanAddress : T("brak adresu", "no address")));

        int columnWidth = Math.Min(S(172), (Width - S(24)) / w.Count), left = S(12), b = S(38), y = S(LineY);
        int[] centers = [.. w.Select((_, i) => left + columnWidth / 2 + (int)((Width - 2L * left - columnWidth) * i / Math.Max(1, w.Count - 1)))];
        for (int i = 0; i < w.Count; i++)
        {
            int center = centers[i], ik = S(24);
            DrawBox(g, new Rectangle(center - b / 2, y - b / 2, b, b), 11, dimmed ? Backdrop : Highlight);
            DrawGlyph(g, w[i].I, new RectangleF(center - ik / 2f, y - ik / 2f, ik, ik), dimmed ? Muted : Accent);
            void Caption(string text, Font f, Color k, int top) =>
                DrawString(g, text, f, k, new Rectangle(center - columnWidth / 2, y + b / 2 + S(top), columnWidth, S(18)), SingleLine | TextFormatFlags.HorizontalCenter);
            Caption(w[i].Name, F(13, 1), dimmed ? Muted : Ink, 3);
            Caption(w[i].A, F(12), Muted, 21);
            Caption(w[i].B, F(12), Muted, 37);
        }
        for (int i = 0; i + 1 < w.Count; i++)
        {
            bool wg = i == 0 && HasWireGuard;
            DrawSegment(g, centers[i] + b / 2 + S(10), centers[i + 1] - b / 2 - S(10), y, wg ? "WireGuard" : "VXLAN " + t.Profile.Vxlan!.Vni, wg,
                wg ? t.View == TunnelView.Connected : t.VxlanWorks, wg && t.View == TunnelView.NotResponding);
        }
    }

    private void DrawSegment(Graphics g, int x1, int x2, int y, string name, bool padlock, bool alive, bool broken)
    {
        if (x2 - x1 < S(10)) return;
        Color k = broken ? Warn : alive ? Divider : Muted;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var p = new Pen(k, 4 * DpiScale))
        {
            if (!alive) p.DashPattern = [2, 1.2f];
            g.DrawLine(p, x1, y, x2, y);
        }
        if (broken)
        {
            int b = S(24), sx = (x1 + x2) / 2;
            using (var back = new SolidBrush(BackColor)) g.FillRectangle(back, sx - S(18), y - b / 2, S(36), b);
            DrawGlyph(g, Glyph.Warning, new RectangleF(sx - b / 2f, y - b / 2f - DpiScale, b, b), k);
        }
        if (alive && _animations)
        {
            float f = Environment.TickCount64 % 2800 / 2800f, r = 4 * DpiScale;
            using var outgoing = new SolidBrush(Download);
            using var incoming = new SolidBrush(Accent);
            g.FillEllipse(outgoing, x1 + (x2 - x1) * f - r, y - r - DpiScale, 2 * r, 2 * r);
            g.FillEllipse(incoming, x2 - (x2 - x1) * f - r, y - r + DpiScale, 2 * r, 2 * r);
        }
        int kl = padlock ? S(14) : 0, padding = padlock ? S(4) : 0, w = MeasureString(name, F(12, 1)).Width, x = (x1 + x2 - w - kl - padding) / 2, top = y - S(broken ? 34 : 27);
        Color kt = broken ? Warn : alive ? Download : Muted;
        if (padlock) DrawGlyph(g, Glyph.Padlock, new RectangleF(x, top + S(1), kl, kl), kt);
        DrawString(g, name, F(12, 1), kt, new Rectangle(x + kl + padding, top, w, S(17)));
    }
}

/// <summary>A warning about overlapping networks. The connection works, so it is a separate bar, not an error.</summary>
internal sealed class CollisionBar : Card
{
    private readonly TextLabel _text;
    private readonly ActionButton _button;

    public CollisionBar(Action resolve)
    {
        Outlined = false;
        Padding = new Padding(S(12), S(6), S(6), S(6));
        Skip(true);
        _text = new TextLabel("", 13, 1, Warn) { Ellipsis = true };
        _button = new ActionButton(T("Rozwiąż", "Resolve"), resolve);
        Controls.Add(new RowLayout(_text, new Spacer(), _button));
    }

    /// <param name="overlap">An overlap chosen by the user. A real collision takes precedence over it.</param>
    public void SetTexts(string collision, string overlap)
    {
        bool problem = collision.Length > 0;
        Color back = problem ? WarnBackdrop : Highlight;
        if (BackColor != back)
        {
            BackColor = back;
            Invalidate(true);
        }
        if (problem || overlap.Length > 0)
        {
            _text.SetText(problem ? T("Sieci się pokrywają · ", "Networks overlap · ") + collision : overlap, problem ? Warn : Ink);
            _button.SetText(problem ? T("Rozwiąż", "Resolve") : T("Zmień wybór", "Change choice"));
        }
        Skip(!problem && overlap.Length == 0);
    }
}

/// <summary>Current speed, total and a chart of the last minute.</summary>
internal sealed class TrafficCard : Card
{
    private TunnelProcess? _t;
    private bool _wasActive;

    protected override int Arrange(int width, int height, bool apply) => S(174);

    public void SetTunnel(TunnelProcess t)
    {
        if (t.IsActive || _wasActive || _t != t) Invalidate();
        (_t, _wasActive) = (t, t.IsActive);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_t is not { } t) return;
        Graphics g = e.Graphics;
        int x = S(16), w = Width - 2 * x;
        string since = t.IsActive ? StateTexts.Since(t) : T("Bez sesji", "No session");
        int na = MeasureString(since, F(12)).Width;
        DrawString(g, T("Ruch · ostatnia minuta", "Traffic · last minute"), F(15, 2), Ink, new Rectangle(x, S(12), w - na - S(8), S(24)));
        DrawString(g, since, F(12), Muted, new Rectangle(x + w - na, S(12), na, S(24)));
        var (download, upload) = t.Meter.Now;
        DrawDirection(T("↓ Odebrano", "↓ Received"), t.State?.Received ?? 0, download, Download, x);
        DrawDirection(T("↑ Wysłano", "↑ Sent"), t.State?.Sent ?? 0, upload, Accent, x + w / 2);

        var r = new Rectangle(x, S(80), w, S(76));
        using (var gridPen = new Pen(Outline))
            foreach (int y in new[] { r.Top, r.Top + r.Height / 2, r.Bottom }) g.DrawLine(gridPen, r.Left, y, r.Right, y);
        (double Download, double Upload)?[] pr = [.. t.Meter.History];
        if (pr.Length < 2 || !t.IsActive) return;   // the chart of the old session does not stay after disconnecting
        double peak = Math.Max(1024, pr.Max(p => p is { } v ? Math.Max(v.Download, v.Upload) : 0));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        DrawCurve(v => v.Upload, Accent);
        DrawCurve(v => v.Download, Divider);
        string scale = StateTexts.Bytes(peak) + "/s";
        int sw = MeasureString(scale, F(11)).Width;
        DrawString(g, scale, F(11), Muted, new Rectangle(r.Right - sw, r.Top - S(16), sw, S(15)));

        void DrawDirection(string description, long sum, double now, Color k, int left)
        {
            int p = DrawString(g, t.IsActive ? $"{(w < S(470) ? description[..1] : description)} {StateTexts.Bytes(sum)}" : $"{description} —", F(14), k, left, S(42), S(22), w / 2 - S(6));
            if (t.IsActive) DrawString(g, StateTexts.Bytes(now) + "/s", F(14, 2), k, p + S(7), S(42), S(22), left + w / 2 - p - S(10));
        }

        void DrawCurve(Func<(double Download, double Upload), double> what, Color color)
        {
            using var p = new Pen(color, 2.2f * DpiScale) { LineJoin = LineJoin.Round };
            var points = new List<PointF>();
            void DrawLine()
            {
                if (points.Count > 1) g.DrawLines(p, [.. points]);
                points.Clear();
            }
            for (int i = 0; i < pr.Length; i++)
            {
                if (pr[i] is not { } v) { DrawLine(); continue; }   // a gap in the measurement stays a gap
                points.Add(new PointF(r.Right - (pr.Length - 1 - i) * r.Width / (float)(TrafficMeter.Samples - 1), (float)(r.Bottom - what(v) / peak * (r.Height - 2 * DpiScale))));
            }
            DrawLine();
        }
    }
}
