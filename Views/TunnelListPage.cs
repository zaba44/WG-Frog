// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Ui;
using FrogVXLAN.Processes;
using FrogVXLAN.Service;
using static FrogVXLAN.Ui.Look;

namespace FrogVXLAN.Views;

/// <summary>First start: there are no tunnels yet.</summary>
internal sealed class EmptyPage : Page
{
    private readonly IMainWindow _window;
    private readonly StackLayout _center;

    private sealed class Picture : Control
    {
        public Picture() => SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        public override Size GetPreferredSize(Size m) => new(S(174), S(174));
        protected override void OnPaint(PaintEventArgs e) => DrawPicture(e.Graphics, FrogImage, new Rectangle((Width - Height) / 2, 0, Height, Height));
    }

    /// <summary>Centers a single control horizontally.</summary>
    private sealed class CenteredLayout(Control c) : StackLayout(c)
    {
        protected override int Arrange(int width, int height, bool apply)
        {
            if (Controls.Count == 0) return 0;
            Control d = Controls[0];
            Size r = d.GetPreferredSize(Size.Empty);
            if (r.Width > width) r = d.GetPreferredSize(new Size(width, 0));
            if (apply) d.SetBounds((width - r.Width) / 2, 0, r.Width, r.Height);
            return r.Height;
        }
    }

    public EmptyPage(IMainWindow window)
    {
        _window = window;
        ActionButton[] takeover = InstalledProgram.IsRunning ? [new ActionButton(T("Tunele z wersji zip…", "Tunnels from the zip version…"), window.TakeOverFolder)] : [];
        _center = new StackLayout(new Picture(), new CenteredLayout(new TextLabel(T("Dodaj pierwszy tunel", "Add your first tunnel"), 26, 2)),
            new CenteredLayout(new TextLabel(T("Wklej konfigurację albo zaimportuj tunele z aplikacji WireGuard.", "Paste a configuration or import tunnels from the WireGuard app."), 14, 0, Muted)),
            new CenteredLayout(new RowLayout([new ActionButton(T("Dodaj", "Add"), window.Add, ButtonKind.Primary, Glyph.Plus), new ActionButton("Import…", window.Import), .. takeover]))) { Gap = 14 };
        Controls.Add(_center);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (_center == null) return;
        int w = Math.Min(Width - S(40), S(560)), h = _center.GetPreferredSize(new Size(w, 0)).Height;
        _center.SetBounds((Width - w) / 2, Math.Max(S(10), (Height - h) / 2 - S(20)), w, h);
    }

    public override Page Recreate() => new EmptyPage(_window);
}

internal sealed class TunnelListPage : Page
{
    private readonly IMainWindow _window;
    private readonly StackLayout _left, _right;
    private readonly StackLayout _rows = new() { Gap = 0 };
    private readonly ListGroup _activeGroup = new(), _othersGroup = new();
    private readonly TextLabel _nothingLabel = new("", 14, 0, Muted);
    private readonly ScrollArea _list;
    private readonly TextField _search;
    private readonly ActionButton[] _filterButtons;
    private readonly ActionButton _compactButton, _detailedButton;
    private readonly TextLabel _counter, _name;
    private readonly CheckOption _atStart, _beforeSignIn, _favorite;
    private readonly TextLabel _networks;
    private readonly RowLayout _networksRow;
    private readonly ActionButton _editButton, _removeButton, _connectButton;
    private readonly ConnectionCard _connectionCard;
    private readonly CollisionBar _collision;
    private readonly TrafficCard _trafficCard = new();
    private readonly TextField _details;
    private readonly ScrollArea _scroll;
    private readonly TunnelMenu _menu;
    private bool _refreshing, _shown;

    /// <summary>After a click on a switch the list stays still for a moment, so that a second click in the same place does not hit another tunnel.</summary>
    private long _holdOrderUntil;

    public TunnelListPage(IMainWindow window)
    {
        _window = window;
        _menu = new TunnelMenu(window);
        _counter = new TextLabel("", 18, 2);
        _search = new TextField(window.SearchText, placeholder: T("Szukaj po nazwie lub adresie", "Search by name or address"));
        _search.Inner.AccessibleName = T("Szukaj tunelu", "Search for a tunnel");
        _search.Inner.TextChanged += (_, _) => { if (window.SearchText == _search.Value) return; window.SearchText = _search.Value; Rearrange(true); };
        _search.Inner.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) _search.Value = "";
            else if (e.KeyCode is Keys.Down or Keys.Enter && VisibleRows().FirstOrDefault() is { } w) { window.SelectedTunnel = w.Tunnel; w.Focus(); }
            else return;
            e.SuppressKeyPress = e.Handled = true;
        };
        _filterButtons = [.. new[] { T("Wszystkie", "All"), T("Włączone", "Active"), T("Ulubione", "Favourites") }.Select((n, i) => new ActionButton(n, () => { window.Filter = (ListFilter)i; FilterChanged(); }, ButtonKind.Filter))];
        _compactButton = new ActionButton(T("Zwarty", "Compact"), () => SetDetailed(false), ButtonKind.Filter);
        _detailedButton = new ActionButton(T("Szczegółowy", "Detailed"), () => SetDetailed(true), ButtonKind.Filter);
        _rows.Controls.AddRange([_activeGroup, _othersGroup, _nothingLabel]);
        _list = new ScrollArea(_rows) { Tag = "fill", BackColor = Surface };
        _left = new StackLayout(new RowLayout(_counter, new Spacer(), new ActionButton("Import…", window.Import), new ActionButton(T("Dodaj", "Add"), window.Add, ButtonKind.Primary, Glyph.Plus)),
            _search, new RowLayout(_filterButtons) { Gap = 6 }, _list,
            new RowLayout(_compactButton, _detailedButton, new Spacer(), new ActionButton(T("Eksport…", "Export…"), window.Export, ButtonKind.Filter)) { Gap = 6 }) { BackColor = Surface, Gap = 10 };
        _left.Paint += (_, e) =>
        {
            using var p = new Pen(Outline);
            e.Graphics.DrawLine(p, _left.Width - 1, 0, _left.Width - 1, _left.Height);
        };

        _name = new TextLabel("", 23, 2) { Ellipsis = true };
        _atStart = new CheckOption(T("Łącz przy starcie", "Connect at startup"), false);
        _atStart.CheckedChanged += (_, _) => { if (!_refreshing) ForSelected(t => window.SetAutoConnect(t, _atStart.Checked)); };
        _beforeSignIn = new CheckOption(T("Przed zalogowaniem", "Before sign-in"), false);
        _beforeSignIn.CheckedChanged += (_, _) => { if (!_refreshing) ForSelected(t => window.SetBeforeSignIn(t, _beforeSignIn.Checked)); };
        _favorite = new CheckOption(T("Ulubiony", "Favourite"), false);
        _favorite.CheckedChanged += (_, _) => { if (!_refreshing) ForSelected(t => window.SetFavorite(t, _favorite.Checked)); };
        _networks = new TextLabel("", 13, 0, Muted) { Ellipsis = true };
        _networksRow = new RowLayout(_networks, new ActionButton(T("Zaufane sieci…", "Trusted networks…"), () => ForSelected(window.EditNetworks), ButtonKind.Filter));
        _editButton = new ActionButton(T("Zmień", "Edit"), () => ForSelected(window.Edit));
        _removeButton = new ActionButton(T("Usuń", "Delete"), () => ForSelected(window.Remove));
        _connectButton = new ActionButton(T("Rozłącz", "Disconnect"), () => ForSelected(window.Toggle));
        _connectionCard = new ConnectionCard(() => ForSelected(window.MikroTik));
        _collision = new CollisionBar(() => ForSelected(window.ResolveCollision));
        _details = new TextField("", 14, readOnly: true);
        var expand = new ActionButton(T("Szczegóły i dziennik", "Details and log"), () => { window.DetailsExpanded = !window.DetailsExpanded; ToggleDetails(); }, ButtonKind.Flat, Glyph.ChevronDown);
        _right = new StackLayout(new RowLayout(_name, new Spacer(), _connectButton), new RowLayout(_atStart, _beforeSignIn, _favorite, new Spacer(), _editButton, _removeButton), _networksRow, _connectionCard, _collision, _trafficCard, new RowLayout(expand));
        _scroll = new ScrollArea(_right) { Padding = new Padding(S(20), S(16), S(20), S(16)) };
        Controls.AddRange([_left, _scroll]);
        ToggleDetails();
        RefreshState();
    }

    private void ForSelected(Action<TunnelProcess> what)
    {
        if (_window.SelectedTunnel is { } t) what(t);
    }

    private void ToggleDetails()
    {
        bool exists = _right.Controls.Contains(_details), ma = _window.DetailsExpanded;
        if (exists == ma) return;
        if (ma) _right.Controls.Add(_details); else _right.Controls.Remove(_details);
        LayoutPanel.Relayout(_right);
        RefreshState();
        if (ma && IsHandleCreated) _scroll.ScrollToEnd();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _details.Dispose();   // a collapsed field does not belong to the window, so it would not be disposed on its own
            _menu.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (_left == null || _scroll == null) return;
        int w = Math.Clamp(Width * 37 / 100, S(322), S(420)), m = S(Width < S(900) ? 10 : 16);
        if (_left.Padding.Left != m) _left.Padding = new Padding(m, m, m, S(8));
        int b = S(Width < S(900) ? 12 : 20);
        if (_scroll.Padding.Left != b) _scroll.Padding = new Padding(b, m, b, m);
        _left.SetBounds(0, 0, w, Height);
        _scroll.SetBounds(w, 0, Width - w, Height);
    }

    public override Page Recreate() => new TunnelListPage(_window);

    public override void RefreshState()
    {
        if (!Rows.Select(w => w.Tunnel).ToHashSet().SetEquals(_window.Tunnels))
        {
            _rows.SuspendLayout();
            foreach (TunnelRow w in Rows.ToArray()) w.Dispose();
            foreach (TunnelProcess t in _window.Tunnels) _rows.Controls.Add(new TunnelRow(t, _window, () => _holdOrderUntil = Environment.TickCount64 + 1500) { ContextMenuStrip = _menu });
            _rows.ResumeLayout(false);
            _counter.SetText(T($"Tunele · {_window.Tunnels.Count}", $"Tunnels · {_window.Tunnels.Count}"));
            _drawnKey = null;
        }
        Rearrange(false);
        foreach (TunnelRow w in Rows) w.RefreshState();

        if (_window.SelectedTunnel is not { } z) return;
        _refreshing = true;
        _name.SetText(z.Profile.Name);
        _atStart.Checked = z.Profile.ConnectAtStart || z.Service != null;
        _atStart.Enabled = z.Service == null;   // the service always connects it
        _beforeSignIn.Checked = z.Service != null;
        _beforeSignIn.Enabled = !_window.IsBusy && z.Phase != TunnelPhase.Disconnecting;
        _favorite.Checked = z.Profile.IsFavorite;
        _refreshing = false;
        string networks = _window.NetworkNames(z);
        _networks.SetText(networks.Length > 0 ? T($"Łączy się sam poza {(networks.Contains(", ") ? "sieciami" : "siecią")}: {networks}", $"Connects automatically outside: {networks}") : T("Łączy się sam w każdej sieci.", "Connects automatically on every network."));
        _networksRow.Skip(!z.Profile.ConnectAtStart && z.Service == null);
        _removeButton.Enabled = !z.IsActive && !_window.IsBusy;
        _editButton.SetText(z.IsActive ? T("Podgląd", "View") : T("Zmień", "Edit"));
        _editButton.Enabled = z.IsActive ? z.Profile.HasWireGuard : !_window.IsBusy;
        _connectButton.SetText(z.IsActive ? T("Rozłącz", "Disconnect") : T("Połącz", "Connect"));
        _connectButton.Enabled = z.IsActive ? z.Phase != TunnelPhase.Disconnecting : !_window.IsBusy;
        _connectionCard.SetTunnel(z);
        _collision.SetTexts(z.IsActive ? z.CollisionText : "", z.IsActive ? z.OverlapText : "");
        _trafficCard.SetTunnel(z);
        if (_window.DetailsExpanded) ShowDetails(z);
    }

    private IEnumerable<TunnelRow> Rows => _rows.Controls.OfType<TunnelRow>();
    private IEnumerable<TunnelRow> VisibleRows() => Rows.Where(w => !w.Skipped);

    public void FilterChanged()
    {
        _search.Value = _window.SearchText;
        Rearrange(true);
    }

    private void SetDetailed(bool detailed)
    {
        if (_window.DetailedList == detailed) return;
        _window.DetailedList = detailed;
        Rearrange(true);
        if (Rows.FirstOrDefault(w => w.Tunnel == _window.SelectedTunnel && !w.Skipped) is { } w) _list.EnsureVisible(w);
    }

    private static bool Matches(TunnelProcess t, string s)
    {
        if (s.Length == 0) return true;
        bool Has(string x) => x.Contains(s, StringComparison.CurrentCultureIgnoreCase);
        return Has(t.Profile.Name) || Has(t.Endpoints.Address) || Has(t.Endpoints.Server);   // decrypted only while searching
    }

    private string? _drawnKey;

    /// <summary>
    /// Active ones at the top, the rest below, both parts in alphabetical order. Rows are only moved and hidden, never created
    /// again, so the list does not flicker and keeps its scroll position and keyboard focus.
    /// </summary>
    private void Rearrange(bool immediately)
    {
        if (!immediately && _drawnKey != null && Environment.TickCount64 < _holdOrderUntil) return;
        for (int i = 0; i < _filterButtons.Length; i++) _filterButtons[i].IsSelected = i == (int)_window.Filter;
        _compactButton.IsSelected = !_window.DetailedList;
        _detailedButton.IsSelected = _window.DetailedList;
        string s = _window.SearchText.Trim();
        TunnelRow[] matching = [.. Rows.Where(w => Matches(w.Tunnel, s) && _window.Filter switch { ListFilter.Active => StateTexts.IsOn(w.Tunnel), ListFilter.Favorites => w.Tunnel.Profile.IsFavorite, _ => true })
            .OrderBy(w => w.Tunnel.Profile.Name, StringComparer.CurrentCultureIgnoreCase)];
        TunnelRow[] activeRows = [.. matching.Where(w => StateTexts.IsOn(w.Tunnel))], rest = [.. matching.Where(w => !StateTexts.IsOn(w.Tunnel))];
        string key = $"{_window.DetailedList}|{_window.Filter}|{s}|{string.Join(',', activeRows.Select(w => w.Tunnel.Profile.Id))}|{string.Join(',', rest.Select(w => w.Tunnel.Profile.Id))}";
        if (key == _drawnKey) return;
        bool newList = immediately && _drawnKey != null;
        _drawnKey = key;

        _rows.SuspendLayout();
        _activeGroup.SetGroup($"{(activeRows.Any(w => !w.Tunnel.IsActive) ? T("Włączone i nieudane", "Active and failed") : T("Włączone", "Active"))} · {activeRows.Length}", activeRows.Length == 0);
        _othersGroup.SetGroup(T($"Pozostałe · {rest.Length}", $"Other · {rest.Length}"), rest.Length == 0 || activeRows.Length == 0);
        _nothingLabel.Skipped = matching.Length > 0;
        _nothingLabel.SetText(s.Length > 0 ? T("Nie ma takiego tunelu.", "No such tunnel.") : _window.Filter == ListFilter.Active ? T("Żaden tunel nie jest włączony.", "No tunnel is on.") : T("Oznacz tunel gwiazdką, a pojawi się tutaj.", "Mark a tunnel with a star and it will appear here."));
        var set = matching.ToHashSet();
        foreach (TunnelRow w in Rows) w.SetMode(!set.Contains(w), _window.DetailedList);
        Control[] ordered = [_activeGroup, .. activeRows, _othersGroup, .. rest, _nothingLabel];
        for (int i = 0; i < ordered.Length; i++)
        {
            if (_rows.Controls.GetChildIndex(ordered[i]) != i) _rows.Controls.SetChildIndex(ordered[i], i);
            ordered[i].TabIndex = i;
        }
        _rows.ResumeLayout(false);
        LayoutPanel.Relayout(_rows);
        if (newList) _list.ScrollToStart();
        else if (_holdOrderUntil > 0 && Rows.FirstOrDefault(w => w.Tunnel == _window.SelectedTunnel && !w.Skipped && StateTexts.IsOn(w.Tunnel)) is { } activeRow)
            _list.EnsureVisible(activeRow);   // a tunnel turned on at the bottom of the list moved to the top, so follow it
        _holdOrderUntil = 0;
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        // The page is created again after every return from editing. In a long list the selected tunnel would be out of view.
        if (!Visible || _shown || !IsHandleCreated) return;
        _shown = true;
        BeginInvoke(() => { if (Rows.FirstOrDefault(w => w.Tunnel == _window.SelectedTunnel && !w.Skipped) is { } w) _list.EnsureVisible(w); });
    }

    private void ShowDetails(TunnelProcess t)
    {
        var l = new List<string>();
        if (t.Phase == TunnelPhase.Error) l.Add(T("Błąd: ", "Error: ") + t.Error);
        if (t.CollisionText.Length > 0) l.Add(t.CollisionText);
        if (t.OverlapText.Length > 0) l.Add(t.OverlapText);
        if (t.State is { } s)
        {
            if (t.Profile.HasWireGuard)
            {
                l.Add(T($"Trasy: {(t.LastRequest?.Routes is { Count: > 0 } r ? string.Join(", ", r) : "brak")}", $"Routes: {(t.LastRequest?.Routes is { Count: > 0 } r2 ? string.Join(", ", r2) : "none")}"));
                l.Add(T($"Klucz publiczny tego komputera: {s.PublicKey}", $"This computer's public key: {s.PublicKey}"));
            }
            if (s.VxlanText != null) l.Add(T($"VXLAN: {s.VxlanText}. Ramki: {s.VxlanCounters}", $"VXLAN: {s.VxlanText}. Frames: {s.VxlanCounters}"));
        }
        string text = (l.Count > 0 ? string.Join("\r\n", l) + "\r\n\r\n" : "") + _window.LogText;
        TextBox p = _details.Inner;
        if (p.Text == text || p.SelectionLength > 0) return;   // do not clear the selection while it is being copied
        p.Text = text;
        p.SelectionStart = text.Length;
        if (p.IsHandleCreated) p.ScrollToCaret();
    }
}

/// <summary>The header of a part of the list.</summary>
internal sealed class ListGroup : Control, ISkippable
{
    public bool Skipped { get; private set; }

    public ListGroup()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        AccessibleRole = AccessibleRole.StaticText;
    }

    public void SetGroup(string text, bool skip)
    {
        (Text, Skipped, Visible) = (text, skip, !skip);
        Invalidate();
    }

    public override Size GetPreferredSize(Size m) => new(m.Width, S(28));

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Surface);
        DrawString(e.Graphics, Text, F(12, 1), Muted, new Rectangle(S(8), S(6), Width - S(8), Height - S(8)));
    }
}

/// <summary>One tunnel in the list: a single line or, in the detailed view, three.</summary>
internal sealed class TunnelRow : Control, ISkippable
{
    private readonly IMainWindow _window;
    private readonly ToggleSwitch _toggle;
    private string _drawnKey = "";
    private bool _hover, _detailed;

    public TunnelProcess Tunnel { get; }
    public bool Skipped { get; private set; }

    public TunnelRow(TunnelProcess t, IMainWindow window, Action onToggled)
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        (Tunnel, _window) = (t, window);
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.ListItem;
        _toggle = new ToggleSwitch(T("Tunel ", "Tunnel ") + t.Profile.Name, () => { onToggled(); window.SelectedTunnel = t; window.Toggle(t); });
        Controls.Add(_toggle);
    }

    public void SetMode(bool skip, bool detailed)
    {
        if (_detailed != detailed) { _detailed = detailed; Invalidate(); }
        if (Skipped == skip) return;
        Skipped = skip;
        Visible = !skip;
    }

    public override Size GetPreferredSize(Size m) => new(m.Width, S(_detailed ? 78 : 34));

    private int NameHeight => _detailed ? S(38) : Height;
    private Rectangle StarBounds => new(_toggle.Left - S(28), (NameHeight - S(26)) / 2, S(26), S(26));

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (_toggle == null) return;
        Size r = _toggle.GetPreferredSize(Size.Empty);
        _toggle.SetBounds(Width - r.Width - S(9), (NameHeight - r.Height) / 2, r.Width, r.Height);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) => Invalidate();
    protected override void OnLostFocus(EventArgs e) => Invalidate();

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && StarBounds.Contains(e.Location)) { _window.SetFavorite(Tunnel, !Tunnel.Profile.IsFavorite); return; }
        Focus();
        _window.SelectedTunnel = Tunnel;
    }

    protected override bool IsInputKey(Keys k) => k is Keys.Up or Keys.Down or Keys.Enter || base.IsInputKey(k);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space) _window.SelectedTunnel = Tunnel;
        else if (e.KeyCode is Keys.Up or Keys.Down)
        {
            TunnelRow[] w = [.. Parent!.Controls.OfType<TunnelRow>().Where(x => !x.Skipped)];
            int i = Array.IndexOf(w, this) + (e.KeyCode == Keys.Up ? -1 : 1);
            if (i < 0 || i >= w.Length) return;
            w[i].Focus();
            _window.SelectedTunnel = w[i].Tunnel;
        }
        else return;
        e.Handled = true;
    }

    private (StateDescription State, string Beside, string Traffic) Content()
    {
        bool on = Tunnel.IsActive;
        string vx = on && Tunnel.Profile.Vxlan != null ? "VXLAN " + StateTexts.VxlanText(Tunnel) : "", since = StateTexts.Since(Tunnel);
        return (StateTexts.Describe(Tunnel), since + (since.Length > 0 && vx.Length > 0 ? " · " : "") + vx,
            on ? $"↓ {StateTexts.Bytes(Tunnel.State?.Received ?? 0)}   ↑ {StateTexts.Bytes(Tunnel.State?.Sent ?? 0)}" : "");
    }

    /// <summary>The compact view: traffic for a working tunnel, the state name for any other. A tunnel that is off needs no description.</summary>
    private string ShortText(StateDescription s)
    {
        if (!StateTexts.IsOn(Tunnel)) return "";
        if (Tunnel.View != TunnelView.Connected || StateTexts.HasProblem(Tunnel)) return s.Text;
        double b = Math.Max(Tunnel.Meter.Now.Download, Tunnel.Meter.Now.Upload);
        return b < 1024 ? T("Połączony", "Connected") : (Tunnel.Meter.Now.Download >= Tunnel.Meter.Now.Upload ? "↓ " : "↑ ") + StateTexts.Bytes(b) + "/s";
    }

    public void RefreshState()
    {
        var (s, beside, traffic) = Content();
        string key = string.Join('|', Tunnel.Profile.Name, s.Text, beside, traffic, ShortText(s), _window.SelectedTunnel == Tunnel, Tunnel.Profile.ConnectAtStart, Tunnel.Service != null, Tunnel.Profile.IsFavorite, Tunnel.TrustedNow);
        _toggle.Enabled = Tunnel.Phase != TunnelPhase.Disconnecting;
        if (_toggle.Checked != Tunnel.IsActive) _toggle.Checked = Tunnel.IsActive;
        if (key == _drawnKey) return;
        _drawnKey = key;
        Text = AccessibleName = $"{Tunnel.Profile.Name}, {s.Text}{(Tunnel.Profile.IsFavorite ? T(", ulubiony", ", favourite") : "")}";   // Text is also seen by readers that ask for the window title
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        bool selected = _window.SelectedTunnel == Tunnel;
        Color back = selected ? Highlight : _hover ? Backdrop : Surface;
        g.Clear(selected ? Surface : back);
        if (selected) DrawBox(g, ClientRectangle, 9, back, Accent);
        else
        {
            using var line = new Pen(Outline);
            g.DrawLine(line, 0, Height - 1, Width, Height - 1);
        }
        if (Focused && ShowFocusCues) DrawBox(g, ClientRectangle, 9, null, Accent, 2 * DpiScale);
        if (_toggle.BackdropColor != back) { _toggle.BackdropColor = back; _toggle.Invalidate(); }
        Rectangle star = StarBounds;
        DrawStar(g, new RectangleF(star.X + S(5), star.Y + S(5), S(16), S(16)), Tunnel.Profile.IsFavorite);

        var (s, beside, traffic) = Content();
        int x = S(9), right = star.X - S(4);
        string start = !_detailed && !Tunnel.IsActive && Tunnel.TrustedNow.Length > 0 ? T("zaufana sieć", "trusted network") : Tunnel.Service != null ? "↗ Windows" : Tunnel.Profile.ConnectAtStart ? "↗ Start" : "";
        if (!_detailed)
        {
            int b = S(15);
            if (StateTexts.IsOn(Tunnel)) DrawGlyph(g, s.Icon, new RectangleF(x, (Height - b) / 2f, b, b), s.Color, 3);
            else DrawBox(g, new Rectangle(x + S(4), (Height - S(7)) / 2, S(7), S(7)), 4, Track);
            x += b + S(8);
            string shortText = ShortText(s);
            if (shortText.Length == 0) (shortText, s) = (start, s with { Color = Muted });
            int na = shortText.Length == 0 ? 0 : Math.Min(MeasureString(shortText, F(12)).Width, (right - x) * 55 / 100) + S(8);
            DrawString(g, Tunnel.Profile.Name, F(14, 1), Ink, x, 0, Height - 1, right - x - na);
            if (na > 0) DrawString(g, shortText, F(12), s.Color, new Rectangle(right - na + S(8), 0, na - S(8), Height - 1));
            return;
        }
        int startWidth = start.Length == 0 ? 0 : MeasureString(start, F(12)).Width + S(7);
        int k = DrawString(g, Tunnel.Profile.Name, F(16, 1), Ink, x, S(6), S(24), right - x - startWidth);
        if (startWidth > 0) DrawString(g, start, F(12), Muted, k + S(7), S(7), S(24));
        k = StateBadge.Draw(g, s.Icon, s.Text, s.Color, s.Backdrop, x, S(31), S(22), Width - 2 * x);
        DrawString(g, beside, F(12), Muted, k + S(7), S(31), S(22), Width - x - k - S(7));
        DrawString(g, traffic.Length > 0 ? traffic : "↓ —   ↑ —", F(12), Muted, x, S(55), S(18), Width - 2 * x);
    }
}
