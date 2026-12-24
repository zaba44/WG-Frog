// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Ui;
using FrogVXLAN.Processes;
using static FrogVXLAN.Ui.Look;

namespace FrogVXLAN.Views;

/// <summary>Below the header on every page: how many tunnels work, how many have a problem and the total traffic.</summary>
internal sealed class StatusStripe : Panel
{
    private readonly IMainWindow _window;
    private readonly CounterButton _counter;
    private readonly ActionButton _disconnect, _newVersion;
    private bool _disconnectShown;

    /// <summary>The whole text is a button, so it can also be reached with the keyboard.</summary>
    private sealed class CounterButton : Button
    {
        private bool _hover;
        private (int Working, int Connecting, int Problem, int Total, string Traffic) _d;

        public CounterButton(Action onClick)
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
            (Cursor, UseMnemonic) = (Cursors.Hand, false);
            Click += (_, _) => onClick();
        }

        public void SetCounts((int, int, int, int, string) d)
        {
            if (d == _d && Text.Length > 0) return;
            _d = d;
            Text = string.Join(", ", Parts().Select(c => c.Text));
            Invalidate();
        }

        private IEnumerable<(string Text, Color Color, Glyph? Icon, bool Large)> Parts()
        {
            yield return _d.Working > 0 ? (T($"{(PluralForm(_d.Working) == 1 ? "Pracują" : "Pracuje")} {_d.Working} z {_d.Total}", $"Active: {_d.Working} of {_d.Total}"), Ink, Glyph.Check, true) : (T("Żaden tunel nie pracuje", "No active tunnels"), Muted, Glyph.Dash, true);
            if (_d.Connecting > 0) yield return (T($"łączy się: {_d.Connecting}", $"connecting: {_d.Connecting}"), Accent, Glyph.Clock, false);
            if (_d.Problem > 0) yield return (T($"z problemem: {_d.Problem}", $"with problems: {_d.Problem}"), Warn, Glyph.Warning, false);
            if (_d.Traffic.Length > 0) yield return (_d.Traffic, Muted, null, false);
        }

        /// <summary>Polish plural of the verb: 1 = "pracują" (2-4, 22-24…), 0 = "pracuje" (1, 5-21…).</summary>
        private static int PluralForm(int n) => n % 10 is >= 2 and <= 4 && n % 100 is < 12 or > 14 ? 1 : 0;

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Surface);
            int x = S(8), b = S(16);
            var parts = Parts().ToList();
            int total = x + parts.Sum(c => PartWidth(c)) - S(10);
            if (_hover || Focused && ShowFocusCues) DrawBox(g, new Rectangle(0, S(4), Math.Min(Width, total), Height - S(8)), 7, _hover ? Highlight : null, Focused && ShowFocusCues ? Accent : null);
            foreach (var c in parts)
            {
                if (x >= Width - S(30)) break;
                int tx = x;
                if (c.Icon is { } i)
                {
                    DrawGlyph(g, i, new RectangleF(x, (Height - b) / 2f, b, b), c.Icon == Glyph.Check ? Good : c.Color, c.Large ? 3 : 2);
                    tx += b + S(6);
                }
                DrawString(g, c.Text, F(c.Large ? 15 : 13, c.Large ? 2 : 1), c.Color, tx, 0, Height, Width - tx);
                x += PartWidth(c);
            }
        }

        private static int PartWidth((string Text, Color Color, Glyph? Icon, bool Large) c) =>
            MeasureString(c.Text, F(c.Large ? 15 : 13, c.Large ? 2 : 1)).Width + (c.Icon == null ? 0 : S(22)) + S(18);
    }

    public StatusStripe(IMainWindow window, Action showActive)
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        _window = window;
        BackColor = Surface;
        _counter = new CounterButton(showActive);
        _disconnect = new ActionButton(T("Rozłącz wszystkie", "Disconnect all"), window.DisconnectAll, ButtonKind.Filter) { Visible = false };
        _newVersion = new ActionButton("", window.ShowNewVersion, ButtonKind.Primary) { Visible = false };
        Controls.AddRange([_counter, _newVersion, _disconnect]);
        RefreshState();
    }

    public void RefreshState()
    {
        IReadOnlyList<TunnelProcess> t = _window.Tunnels;
        Visible = t.Count > 0 && !_window.IsLocked;
        bool enabled = t.Any(x => x.IsActive);
        double o = t.Where(x => x.IsActive).Sum(x => x.Meter.Now.Download), w = t.Where(x => x.IsActive).Sum(x => x.Meter.Now.Upload);
        _counter.SetCounts((t.Count(StateTexts.IsWorking), t.Count(x => x.View == TunnelView.Connecting), t.Count(StateTexts.HasProblem), t.Count, enabled ? $"↓ {StateTexts.Bytes(o)}/s   ↑ {StateTexts.Bytes(w)}/s" : ""));
        string version = _window.NewVersion is { } v ? T($"Nowa wersja {v}", $"New version {v}") : "";
        if (_disconnectShown == enabled && _newVersion.Text == version) return;
        _newVersion.SetText(version);
        _newVersion.Visible = version.Length > 0;
        _disconnect.Visible = _disconnectShown = enabled;
        PerformLayout();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (_disconnect == null) return;
        int right = Width - S(16);
        Size r = _disconnect.GetPreferredSize(Size.Empty), n = _newVersion.GetPreferredSize(Size.Empty);
        _disconnect.SetBounds(right - r.Width, (Height - r.Height) / 2, r.Width, r.Height);
        if (_disconnectShown) right -= r.Width + S(10);
        n.Height = r.Height;
        _newVersion.SetBounds(right - n.Width, (Height - n.Height) / 2, n.Width, n.Height);
        if (_newVersion.Text.Length > 0) right -= n.Width + S(10);
        _counter.SetBounds(S(8), 0, right - S(8), Height - 1);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        using var p = new Pen(Outline);
        e.Graphics.DrawLine(p, 0, Height - 1, Width, Height - 1);
    }
}
