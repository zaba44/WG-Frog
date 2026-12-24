// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using static FrogVXLAN.Ui.Look;

namespace FrogVXLAN.Ui;

/// <summary>A flicker-free panel that lays out its children and can tell how much space it needs.</summary>
internal abstract class LayoutPanel : Panel, ISkippable
{
    public int Gap = 12;
    public bool Skipped { get; private set; }

    public void Skip(bool skip)
    {
        if (Skipped == skip) return;
        Skipped = skip;
        Visible = !skip;
        Relayout(this);
    }

    protected LayoutPanel()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Margin = Padding.Empty;
    }

    /// <summary>Lays out (or only measures) for the given width and returns the height needed.</summary>
    protected abstract int Arrange(int width, int height, bool apply);

    public override Size GetPreferredSize(Size available)
    {
        int w = available.Width is > 0 and < 100_000 ? available.Width : NaturalWidth();
        return new Size(w, Arrange(w, 0, false));
    }

    protected virtual int NaturalWidth() => Controls.Cast<Control>().Select(c => c.GetPreferredSize(Size.Empty).Width).DefaultIfEmpty(0).Max() + Padding.Horizontal;

    protected override void OnLayout(LayoutEventArgs e) => Arrange(ClientSize.Width, ClientSize.Height, true);

    protected IEnumerable<Control> VisibleChildren => Controls.Cast<Control>().Where(c => c is not ISkippable { Skipped: true });

    /// <summary>After a content change: lays out all panels up the tree again.</summary>
    public static void Relayout(Control c)
    {
        for (Control? p = c; p != null; p = p.Parent) p.PerformLayout();
    }
}

/// <summary>Visible may be false only because the window is hidden, so the layout asks for its own flag.</summary>
internal interface ISkippable { bool Skipped { get; } }

/// <summary>One below another, full width. A control with Tag = "fill" gets the free height.</summary>
internal class StackLayout : LayoutPanel
{
    public StackLayout(params Control[] children) => Controls.AddRange(children);

    protected override int Arrange(int width, int height, bool apply)
    {
        int w = width - Padding.Horizontal, y = Padding.Top, o = S(Gap);
        Control[] d = [.. VisibleChildren];
        int[] h = [.. d.Select(c => c.GetPreferredSize(new Size(w, 0)).Height)];
        int total = h.Sum() + o * Math.Max(0, d.Length - 1) + Padding.Vertical;
        int rest = Array.FindIndex(d, c => c.Tag is "fill");
        if (apply && rest >= 0) h[rest] = Math.Max(h[rest], h[rest] + height - total);
        for (int i = 0; i < d.Length; y += h[i] + o, i++)
            if (apply) d[i].SetBounds(Padding.Left, y, w, h[i]);
        return total;
    }
}

/// <summary>Side by side, vertically centered. A Spacer pushes the rest to the right; when there is not enough room, the row wraps.</summary>
internal sealed class RowLayout : LayoutPanel
{
    public RowLayout(params Control[] children)
    {
        Gap = 9;
        Controls.AddRange(children);
    }

    protected override int NaturalWidth()
    {
        Control[] d = [.. VisibleChildren];
        return d.Sum(c => c.GetPreferredSize(Size.Empty).Width) + S(Gap) * Math.Max(0, d.Length - 1) + Padding.Horizontal;
    }

    protected override int Arrange(int width, int height, bool apply)
    {
        int available = width - Padding.Horizontal, o = S(Gap), y = Padding.Top;
        var line = new List<(Control C, Size R)>();
        var lines = new List<List<(Control C, Size R)>> { line };
        int occupied = 0;
        foreach (Control c in VisibleChildren)
        {
            Size r = c.GetPreferredSize(Size.Empty);
            if (r.Width > available) r = new Size(available, c.GetPreferredSize(new Size(available, 0)).Height);
            int min = c is TextLabel { Ellipsis: true } ? Math.Min(r.Width, S(70)) : r.Width;
            if (line.Count > 0 && occupied + o + min > available)
            {
                lines.Add(line = []);
                occupied = 0;
            }
            occupied += (line.Count > 0 ? o : 0) + min;
            line.Add((c, r));
        }
        foreach (List<(Control C, Size R)> l in lines)
        {
            if (l.Count == 0) continue;
            int h = l.Max(x => x.R.Height), free = available - l.Sum(x => x.R.Width) - o * (l.Count - 1), x = Padding.Left;
            if (lines.Count == 1 && apply) h = Math.Max(h, height - Padding.Vertical);
            foreach ((Control c, Size r) in l)
            {
                int w = r.Width;
                if (c is Spacer) w = Math.Max(0, free);
                else if (free < 0 && c is TextLabel { Ellipsis: true }) w = Math.Max(S(40), w + free);
                if (apply) c.SetBounds(x, y + (h - r.Height) / 2, w, r.Height);
                x += w + o;
            }
            y += h + o;
        }
        return y - o + Padding.Bottom;
    }
}

internal sealed class Spacer : Control
{
    public Spacer() => SetStyle(ControlStyles.Selectable, false);
    public override Size GetPreferredSize(Size available) => new(0, 1);
}

/// <summary>Equal columns; a single one in a narrow window.</summary>
internal sealed class ColumnLayout : LayoutPanel
{
    public ColumnLayout(params Control[] children) => Controls.AddRange(children);

    protected override int Arrange(int width, int height, bool apply)
    {
        int o = S(Gap), n = width < S(420) ? 1 : 2, w = (width - Padding.Horizontal - o * (n - 1)) / n, y = Padding.Top;
        foreach (Control[] row in VisibleChildren.Chunk(n))
        {
            int[] h = [.. row.Select(c => c.GetPreferredSize(new Size(w, 0)).Height)];
            for (int i = 0; i < row.Length && apply; i++) row[i].SetBounds(Padding.Left + i * (w + o), y + (h.Max() - h[i]), w, h[i]);
            y += h.Max() + o;
        }
        return y - o + Padding.Bottom;
    }
}

/// <summary>A frame with rounded corners.</summary>
internal class Card : StackLayout
{
    public Color? Fill;
    public bool Outlined = true;

    public Card(params Control[] children) : base(children)
    {
        Padding = new Padding(S(16));
        BackColor = Surface;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Backdrop);
        DrawBox(e.Graphics, ClientRectangle, 12, Fill ?? BackColor, Outlined ? Outline : null);
    }
}

/// <summary>
/// One control with vertical scrolling, centered when its width is limited. It has its own thin scroll bar, because the system one
/// has a black background in the dark theme and takes space from the content.
/// </summary>
internal class ScrollArea : Panel
{
    private readonly int _maxWidth;
    private readonly ScrollThumb _thumb;
    private readonly Control _content;
    private int _position;

    public ScrollArea(Control content, int maxWidth = 0)
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
        (_maxWidth, _content) = (maxWidth, content);
        BackColor = Backdrop;
        _thumb = new ScrollThumb(this);
        Controls.Add(_thumb);
        Controls.Add(content);
        TrackFocus(content);
    }

    public override Size GetPreferredSize(Size available) => new(available.Width, 0);

    private int Overflow => Math.Max(0, _content.Height + Padding.Vertical - Height);

    public int ScrollPosition
    {
        get => _position;
        private set
        {
            int n = Math.Clamp(value, 0, Overflow);
            if (n == _position) return;
            _position = n;
            _content.Top = Padding.Top - n;
            _thumb.Invalidate();
        }
    }

    public void ScrollToEnd() => ScrollPosition = int.MaxValue;

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (_content == null) return;
        int w = Width - Padding.Horizontal;
        if (_maxWidth > 0) w = Math.Min(w, S(_maxWidth));
        int h = _content.GetPreferredSize(new Size(w, 0)).Height, s = S(10);
        bool thumb = h + Padding.Vertical > Height;
        if (thumb && Padding.Right < s)
        {
            w = Math.Min(w, Width - Padding.Left - s);
            h = _content.GetPreferredSize(new Size(w, 0)).Height;
        }
        _position = Math.Clamp(_position, 0, Math.Max(0, h + Padding.Vertical - Height));
        _content.SetBounds(_maxWidth > 0 ? Math.Max(Padding.Left, (Width - w) / 2) : Padding.Left, Padding.Top - _position, w, h);
        _thumb.Visible = thumb;
        _thumb.SetBounds(Width - s, 0, s, Height);
        _thumb.Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (Overflow == 0) return;
        ScrollPosition -= e.Delta * S(90) / 120;
        if (e is HandledMouseEventArgs h) h.Handled = true;
    }

    /// <summary>The Tab key may move to a control that is not visible.</summary>
    private void TrackFocus(Control c)
    {
        c.Enter += (_, _) => RevealControl(c);
        c.ControlAdded += (_, e) => TrackFocus(e.Control!);
        foreach (Control d in c.Controls) TrackFocus(d);
    }

    /// <summary>Scrolls so that the whole control is visible.</summary>
    public void EnsureVisible(Control c)
    {
        if (!IsHandleCreated || !c.IsHandleCreated) return;
        Rectangle r = RectangleToClient(c.RectangleToScreen(c.ClientRectangle));
        if (r.Top < 0) ScrollPosition += r.Top - S(30);
        else if (r.Bottom > Height) ScrollPosition += r.Bottom - Height + S(30);
    }

    public void ScrollToStart() => ScrollPosition = 0;

    private void RevealControl(Control c)
    {
        if (c.HasChildren || !IsHandleCreated) return;
        Rectangle r = RectangleToClient(c.RectangleToScreen(c.ClientRectangle));
        if (r.Top < 0) ScrollPosition += r.Top - S(12);
        else if (r.Bottom > Height && r.Height < Height / 2) ScrollPosition += r.Bottom - Height + S(12);
    }

    private sealed class ScrollThumb : Control
    {
        private readonly ScrollArea _p;
        private bool _hover;
        private int _grabOffset = -1;

        public ScrollThumb(ScrollArea p)
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            SetStyle(ControlStyles.Selectable, false);
            _p = p;
            Visible = false;
        }

        private Rectangle ThumbBounds
        {
            get
            {
                int total = Math.Max(1, _p.Height + _p.Overflow), h = Math.Max(S(30), Height * _p.Height / total);
                return new Rectangle(0, _p.Overflow == 0 ? 0 : (int)((long)(Height - h) * _p.ScrollPosition / _p.Overflow), Width, h);
            }
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { _grabOffset = -1; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Rectangle u = ThumbBounds;
            if (u.Contains(e.Location)) _grabOffset = e.Y - u.Y;
            else _p.ScrollPosition += e.Y < u.Y ? -_p.Height : _p.Height;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_grabOffset < 0 || Height == ThumbBounds.Height) return;
            _p.ScrollPosition = (int)((long)(e.Y - _grabOffset) * _p.Overflow / (Height - ThumbBounds.Height));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(_p.BackColor);
            Rectangle u = ThumbBounds;
            int g = S(_hover || _grabOffset >= 0 ? 7 : 4);
            DrawBox(e.Graphics, new Rectangle((Width - g) / 2, u.Y + S(2), g, u.Height - S(4)), 4, _hover || _grabOffset >= 0 ? Muted : Track);
        }
    }
}
