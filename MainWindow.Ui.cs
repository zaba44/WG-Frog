// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Diagnostics;
using FrogVXLAN.Ui;
using FrogVXLAN.Views;
using FrogVXLAN.Processes;
using FrogVXLAN.Networking;
using FrogVXLAN.Service;
using FrogVXLAN.Security;
using static FrogVXLAN.Ui.Look;

namespace FrogVXLAN;

/// <summary>Window frame: header, page navigation, theme, scale, tray icon.</summary>
partial class MainWindow : IMainWindow, SettingsPage.ISettingsHost
{
    private const string Support = "https://cuplink.to/zaba44";

    private Panel _header = null!, _host = null!;
    private RowLayout _navigation = null!, _lockRow = null!;
    private StatusStripe _stripe = null!;
    private ActionButton _tunnelsButton = null!, _settingsButton = null!, _helpButton = null!;
    private Page? _page;
    private TrayIcon? _tray;
    private TunnelProcess? _selected;
    private readonly List<string> _lines = [];
    private bool _startsWithWindows, _building;

    private void BuildWindow()
    {
        Text = "WG-Frog";
        AutoScaleMode = AutoScaleMode.None;   // Look.S does the scaling, and a scale change rebuilds the page
        StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true;
        KeyPreview = true;
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { /* the default one stays */ }
        _ = Handle;   // the screen scale is known now, and the log may be written from other threads
        DpiScale = DeviceDpi / 96f;
        Rectangle screen = Screen.FromControl(this).WorkingArea;
        ClientSize = new Size(Math.Min(S(1040), screen.Width - S(40)), Math.Min(S(750), screen.Height - S(60)));
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape && _page is not (TunnelListPage or EmptyPage) && !IsLocked) { e.Handled = true; ShowHome(); } };
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnPreferencesChanged;
    }

    private void OnPreferencesChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (_store.Settings.Theme == AppTheme.FollowWindows && IsHandleCreated) BeginInvoke(() => { if (IsSystemDark() != IsDark) Rebuild(); });
    }

    /// <summary>Redraws the whole window for the theme and scale. Typed text and a pending question move to the new page.</summary>
    private void Rebuild()
    {
        if (_building) return;
        _building = true;
        try
        {
            Look.SetTheme(_store.Settings.Theme switch { AppTheme.Light => false, AppTheme.Dark => true, _ => IsSystemDark() });
            SuspendLayout();
            Page? old = _page;
            Control[] previous = [.. Controls.Cast<Control>()];
            BackColor = Backdrop;
            StyleTitleBar(this);
            MinimumSize = SizeFromClientSize(new Size(S(760), S(520)));

            _tunnelsButton = new ActionButton(T("Tunele", "Tunnels"), () => ShowHome(), ButtonKind.Flat);
            _settingsButton = new ActionButton(T("Ustawienia", "Settings"), ShowSettings, ButtonKind.Flat, Glyph.Settings);
            _helpButton = new ActionButton(T("Pomoc", "Help"), ShowHelp, ButtonKind.Flat);
            var theme = new ActionButton("", () => BeginInvoke(() =>
            {
                _store.Settings.Theme = IsDark ? AppTheme.Light : AppTheme.Dark;
                SettingsChanged(true);
            }), ButtonKind.Flat, IsDark ? Glyph.Sun : Glyph.Moon) { AccessibleName = T("Zmień motyw", "Change theme") };
            var quit = new ActionButton(T("Zakończ", "Quit"), () => BeginInvoke(async () => await Quit(true)), ButtonKind.Flat);
            var support = new ActionButton(T("♥ Wsparcie", "♥ Support"), () => OpenUrl(Support), ButtonKind.Support);
            _header = new RowLayout(new Logo(), new TextLabel("WG-Frog", 20, 2), _navigation = new RowLayout(_tunnelsButton, _settingsButton, _helpButton), new Spacer(), _lockRow = new RowLayout(new ActionButton(T("Zablokuj", "Lock"), LockNow, ButtonKind.Flat, Glyph.Padlock)), theme, quit, support)
            {
                Dock = DockStyle.Top, Height = S(52), BackColor = Surface, Padding = new Padding(S(16), 0, S(16), S(2)),
            };
            _header.Paint += (_, e) => { using var p = new Pen(Outline); e.Graphics.DrawLine(p, 0, _header.Height - 1, _header.Width, _header.Height - 1); };
            _host = new Panel { Dock = DockStyle.Fill, BackColor = Backdrop };
            _stripe = new StatusStripe(this, ShowActive) { Dock = DockStyle.Top, Height = S(40) };
            Controls.Add(_host);
            Controls.Add(_stripe);
            Controls.Add(_header);
            _page = null;
            InsertPage(old?.Recreate() ?? HomePage());
            foreach (Control c in previous) c.Dispose();
            ResumeLayout();
        }
        finally { _building = false; }
        RefreshState();
    }

    private sealed class Logo : Control
    {
        public Logo()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            SetStyle(ControlStyles.Selectable, false);
        }
        public override Size GetPreferredSize(Size m) => new(S(40), S(40));
        protected override void OnPaint(PaintEventArgs e) => DrawPicture(e.Graphics, FrogImage, ClientRectangle);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        DpiScale = e.DeviceDpiNew / 96f;
        Rebuild();
    }

    // For the appearance tests
    internal void ShowForTest(Page s) => Navigate(s, false);
    internal void SetNetworkForTest(string adapter, string gateway, string mac, string wifi) { _sensor.Places = [new(adapter, gateway, mac, wifi)]; _page?.RefreshState(); }
    internal void SetScaleForTest(float scale)
    {
        DpiScale = scale;
        ClientSize = new Size(S(1040), S(750));
        Rebuild();
    }

    private Page HomePage() => _tunnels.Count == 0 ? new EmptyPage(this) : new TunnelListPage(this);

    private void InsertPage(Page s)
    {
        Page? old = _page;
        _page = s;
        _host.SuspendLayout();
        _host.Controls.Add(s);
        s.BringToFront();
        old?.Dispose();
        _host.ResumeLayout();
        _tunnelsButton.IsSelected = s is TunnelListPage or EmptyPage;
        _helpButton.IsSelected = s is HelpPage;
        _settingsButton.IsSelected = s is SettingsPage or SecurityPage or NetworksPage { Tunnel: null };
        s.RefreshState();
        LayoutLock();
    }

    /// <summary>False when the user prefers to stay with the unsaved changes.</summary>
    private bool Navigate(Page next, bool ask = true)
    {
        if (ask && _page is { HasChanges: true } && !QuestionDialog.Confirm(this, T("Wpisane zmiany nie są zapisane. Wyjść bez zapisywania?", "Your changes are not saved. Leave without saving?"), T("Wyjdź", "Leave")))
        {
            next.Dispose();
            return false;
        }
        Page? old = _page;
        // The clicked button is on the old page, so the page is destroyed only after the click has been handled.
        _page = null;
        old?.Hide();
        InsertPage(next);
        if (old != null)
        {
            old.OnAbandoned();
            BeginInvoke(old.Dispose);
        }
        return true;
    }

    /// <summary>Click on the counter: a list of active tunnels only.</summary>
    private void ShowActive()
    {
        IMainWindow o = this;
        if (_page is not TunnelListPage)
        {
            ShowHome();
            if (_page is not TunnelListPage) return;
        }
        (o.Filter, o.SearchText) = (ListFilter.Active, "");
        (_page as TunnelListPage)!.FilterChanged();
    }

    /// <summary>A newly added tunnel must not disappear behind a filter.</summary>
    private void ShowFullList()
    {
        IMainWindow o = this;
        (o.Filter, o.SearchText) = (ListFilter.All, "");
    }

    private void ShowHome(bool ask = true) => Navigate(HomePage(), ask);

    private void ShowHelp()
    {
        if (_page is not HelpPage) Navigate(new HelpPage(() => ShowHome(), s => Navigate(s)));
    }

    public void ShowSettings()
    {
        if (_page is SettingsPage) return;
        Navigate(new SettingsPage(this));
        Task.Run(WindowsStartup.IsEnabled).ContinueWith(t => BeginInvoke(() =>
        {
            _startsWithWindows = t is { IsCompletedSuccessfully: true, Result: true };
            (_page as SettingsPage)?.RefreshNow();
        }));
    }

    /// <summary>Brings the window up from the tray or from behind other windows.</summary>
    private void BringUp()
    {
        _tray?.ClosePopup();
        ShowInTaskbar = true;
        _canShow = true;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
        RefreshState();
        _lockPage?.FocusField();
    }

    private static void OpenUrl(string address)
    {
        try
        {
            // The protected copies have their own temporary folder, where a browser started by us could not write. Explorer starts it as the user would.
            if (UserData.IsSeparate) Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"\"{address}\"") { UseShellExecute = false })?.Dispose();
            else Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
        }
        catch (Exception e) { QuestionDialog.ShowWarning(null, T($"Nie udało się otworzyć przeglądarki ({e.Message}).\nAdres: {address}", $"Could not open the browser ({e.Message}).\nAddress: {address}")); }
    }

    private void RefreshState()
    {
        foreach (TunnelProcess t in _tunnels) if (t.Phase != TunnelPhase.Running) t.CollisionText = t.OverlapText = "";
        if (Visible)
        {
            if (!IsLocked) _page?.RefreshState();
            _stripe.RefreshState();
        }
        _tray?.RefreshState(null);
    }

    // IMainWindow

    IReadOnlyList<TunnelProcess> IMainWindow.Tunnels => _tunnels;
    private bool IsBusy => _busy || _handingOver;
    bool IMainWindow.IsBusy => IsBusy;
    async void IMainWindow.Remove(TunnelProcess t) { if (AllowChanges()) await Remove(t); }
    void IMainWindow.Add() { if (AllowChanges()) Add(); }
    void IMainWindow.Import() { if (AllowChanges()) Import(); }
    bool IMainWindow.DetailsExpanded { get; set; }
    string IMainWindow.LogText => string.Join("\r\n", _lines);

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public TunnelProcess? SelectedTunnel
    {
        get => _selected;
        set { if (_selected == value) return; _selected = value; RefreshState(); }
    }

    async void IMainWindow.Toggle(TunnelProcess t)
    {
        if (t.IsActive ? AllowDisconnect(t) : Allow(ProtectedAction.Connecting, T($"Połączenie „{t.Profile.Name}”", $"Connecting “{t.Profile.Name}”"), t)) await Toggle(t);
    }

    private bool AllowDisconnect(params TunnelProcess[] t) => t.Length == 0 || Allow(ProtectedAction.Disconnecting, t.Length == 1 && !IsLocked ? T($"Rozłączenie „{t[0].Profile.Name}”", $"Disconnecting “{t[0].Profile.Name}”") : T("Rozłączenie tuneli", "Disconnecting tunnels"), t);

    async void IMainWindow.ResolveCollision(TunnelProcess t)
    {
        if (!Allow(MustAsk(ProtectedAction.Disconnecting, t) || MustAsk(ProtectedAction.Connecting, t), T("Ponowne połączenie tunelu", "Reconnecting the tunnel"))) return;
        await Resolve(t);
    }

    void IMainWindow.SetAutoConnect(TunnelProcess t, bool connect)
    {
        if (AllowChanges() && (!connect || AllowAutostart(t.Profile.Id)))
        {
            t.Profile.ConnectAtStart = connect;
            if (!connect) _pendingRetries.Remove(t);
            else t.Rule.MarkManual();   // the check box says what happens at start, not now
            t.TrustedNow = "";
            Save();
        }
        RefreshState();
    }

    void IMainWindow.SetFavorite(TunnelProcess t, bool favorite)
    {
        t.Profile.IsFavorite = favorite;
        Save();
        RefreshState();
    }

    async void IMainWindow.DisconnectAll()
    {
        string[] n = [.. _tunnels.Where(t => t.IsActive).Select(t => t.Profile.Name)];
        if (n.Length == 0 || n.Length > 1 && !QuestionDialog.Confirm(this, T($"Rozłączyć wszystkie włączone tunele ({n.Length})? {string.Join(", ", n)}.", $"Disconnect all active tunnels ({n.Length})? {string.Join(", ", n)}."), T("Rozłącz", "Disconnect"))) return;
        await DisconnectAllWithConsent();
    }

    ListFilter IMainWindow.Filter { get; set; }
    string IMainWindow.SearchText { get; set; } = "";
    bool IMainWindow.DetailedList
    {
        get => _store.Settings.DetailedList;
        set { _store.Settings.DetailedList = value; Save(); }
    }

    // Settings

    AppSettings SettingsPage.ISettingsHost.Settings => _store.Settings;
    bool SettingsPage.ISettingsHost.StartsWithWindows => _startsWithWindows;
    bool SettingsPage.ISettingsHost.HasAdapter => AdapterInstaller.Find() != null;
    bool SettingsPage.ISettingsHost.IsAdapterBusy => _tunnels.Any(t => t.IsActive && t.Profile.Vxlan != null);
    bool SettingsPage.ISettingsHost.IsBusy => IsBusy;
    SettingsPage.TunnelProcessInfo? SettingsPage.ISettingsHost.SelectedInfo => _selected is { } t ? new(t.Profile.Name, t.IsActive) : null;
    List<string> SettingsPage.ISettingsHost.AppTunnels => WireGuardAppTunnels.Running();
    void SettingsPage.ISettingsHost.GoBack() => ShowHome();

    async void SettingsPage.ISettingsHost.SetStartWithWindows(bool enable)
    {
        if (await RunBusy(() => WindowsStartup.Set(enable, Log))) _startsWithWindows = enable;
        else QuestionDialog.ShowWarning(this, T("Nie udało się zmienić startu z Windows. Szczegóły są w dzienniku.", "Could not change starting with Windows. See the log for details."));
        (_page as SettingsPage)?.RefreshNow();
    }

    public void SettingsChanged(bool theme)
    {
        Save();
        if (theme) Rebuild();
    }

    async void SettingsPage.ISettingsHost.ChangeAdapter(bool create)
    {
        if (_busy) return;
        if (!create && !QuestionDialog.Confirm(this, T("Usunąć kartę VXLAN z Windows? Można ją potem założyć od nowa.", "Remove the VXLAN adapter from Windows? You can create it again later."), T("Usuń kartę", "Remove adapter"), true)) return;
        if (!await RunBusy(() => { if (create) AdapterInstaller.Create(Log); else AdapterInstaller.Remove(Log); }))
            QuestionDialog.ShowWarning(this, T("Nie udało się. Szczegóły są w dzienniku.", "That did not work. See the log for details."));
        (_page as SettingsPage)?.RefreshNow();
    }

    async void SettingsPage.ISettingsHost.KillSelected()
    {
        if (_selected is { IsActive: true } t && AllowDisconnect(t)) await Disconnect(t, force: true);
        (_page as SettingsPage)?.RefreshNow();
    }

    async void SettingsPage.ISettingsHost.KillAll()
    {
        if (!_busy && AllowDisconnect([.. _tunnels.Where(t => t.IsActive)])) await KillAll();
        (_page as SettingsPage)?.RefreshNow();
    }

    async void SettingsPage.ISettingsHost.StopAppTunnel(string name)
    {
        if (_busy || !QuestionDialog.Confirm(this, T($"Zatrzymać tunel „{name}” aplikacji WireGuard? Jeśli nie zareaguje w 10 sekund, jego proces zostanie zakończony siłą.", $"Stop the WireGuard app tunnel “{name}”? If it does not respond within 10 seconds, its process will be killed."), T("Zatrzymaj", "Stop"), true)) return;
        if (!await RunBusy(() => WireGuardAppTunnels.Stop(name, Log))) QuestionDialog.ShowWarning(this, T("Nie udało się zatrzymać tunelu. Szczegóły są w dzienniku.", "Could not stop the tunnel. See the log for details."));
        (_page as SettingsPage)?.RefreshNow();
    }
}
