// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Runtime.InteropServices;
using FrogVXLAN.Ui;
using FrogVXLAN.Processes;
using static FrogVXLAN.Ui.Look;

namespace FrogVXLAN.Views;

/// <summary>The tray icon: a tunnel in the color of the state, a popup with switches, and notifications.</summary>
internal sealed partial class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon = new();
    private readonly IMainWindow _window;
    private readonly Action _show, _quit, _disconnectAll;
    private readonly Dictionary<TunnelProcess, TunnelWatcher> _watchers = [];
    private readonly Icon?[] _images = new Icon?[3];
    private TrayPopup? _popup;
    private int _state = -1;

    // Right after sign-in the taskbar does not exist yet or does not respond, and NotifyIcon considers the icon added despite the error.
    private const int MaxAttempts = 20, EverySeconds = 3;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private readonly Action<string> _log;
    private nint _taskbar;
    private int _attempts = MaxAttempts, _seconds;
    private bool _retrying;
    private (string Title, string Text, bool Warning)? _pendingMessage;

    public TrayIcon(IMainWindow window, Action show, Action disconnectAll, Action quit, Action<string> log)
    {
        (_window, _show, _disconnectAll, _quit, _log) = (window, show, disconnectAll, quit, log);
        _icon.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) _show();
            else if (e.Button == MouseButtons.Right) ShowPopup();
        };
        _icon.BalloonTipClicked += (_, _) => _show();
        RefreshState(null);
        _taskbar = FindTaskbar();
        _icon.Visible = true;
        _timer.Tick += (_, _) => WatchIcon();
        _timer.Start();
    }

    /// <summary>
    /// Windows announces to programs that the taskbar has been created, but by default this message does not reach an elevated program.
    /// Without it the icon does not come back after sign-in or after Explorer crashes.
    /// </summary>
    public static void AllowTaskbarMessage() => _ = ChangeWindowMessageFilter(RegisterWindowMessage("TaskbarCreated"), 1);

    /// <summary>Every second: a new taskbar gets the icon, and it is added again until Windows confirms it.</summary>
    private void WatchIcon()
    {
        nint taskbar = FindTaskbar();
        if (taskbar != _taskbar)
        {
            _taskbar = taskbar;
            if (taskbar == 0) return;
            (_attempts, _seconds, _retrying) = (MaxAttempts, 0, true);
            AddAgain();
            return;
        }
        if (taskbar == 0 || _attempts == 0 || ++_seconds % EverySeconds != 0) return;
        if (IsConfirmed())
        {
            _attempts = 0;
            if (_retrying) _log(T("Pasek zadań pojawił się później niż program. Ikona przy zegarze została dodana.", "The taskbar appeared later than the program. The tray icon was added."));
        }
        else if (--_attempts > 0)
        {
            _retrying = true;
            AddAgain();
            return;
        }
        else _log(T("Windows nie potwierdził ikony przy zegarze.", "Windows did not confirm the tray icon."));
        if (_pendingMessage is { } c) Notify(c.Title, c.Text, c.Warning);
        _pendingMessage = null;
    }

    private void AddAgain()
    {
        _icon.Visible = false;
        _icon.Visible = true;
    }

    /// <summary>Whether the taskbar really has our icon. NotifyIcon does not tell, so its window and icon number are taken from it.</summary>
    private bool IsConfirmed()
    {
        const System.Reflection.BindingFlags fieldFlags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        if (typeof(NotifyIcon).GetField("_window", fieldFlags)?.GetValue(_icon) is not NativeWindow window || typeof(NotifyIcon).GetField("_id", fieldFlags)?.GetValue(_icon) is not { } id) return true;
        var n = new NotifyIconIdentifier { Size = (uint)Marshal.SizeOf<NotifyIconIdentifier>(), Window = window.Handle, Id = Convert.ToUInt32(id) };
        return Shell_NotifyIconGetRect(in n, out _) >= 0;
    }

    /// <summary>There is no taskbar in WinPE or while Explorer hangs. A hidden window could not be recovered then.</summary>
    public static bool IsAvailable => FindTaskbar() != 0;
    private static nint FindTaskbar() => FindWindow("Shell_TrayWnd", null);

    /// <summary>0 = nothing is running, 1 = connected, 2 = problem.</summary>
    private int CurrentState()
    {
        if (_window.Tunnels.Any(StateTexts.HasProblem)) return 2;
        return _window.Tunnels.Any(StateTexts.IsWorking) ? 1 : 0;
    }

    /// <param name="u">Null = no notifications.</param>
    public void RefreshState(AppSettings? u)
    {
        int state = CurrentState();
        if (state != _state)
        {
            _state = state;
            _icon.Icon = _images[state] ??= RenderIcon(state);
        }
        TunnelProcess[] active = [.. _window.Tunnels.Where(t => t.IsActive)];
        string description = _window.IsLocked ? T($"WG-Frog: zablokowany, włączone tunele: {active.Length}", $"WG-Frog: locked, active tunnels: {active.Length}") : active.Length == 0 ? T("WG-Frog: rozłączony", "WG-Frog: disconnected") : T($"WG-Frog: pracują {_window.Tunnels.Count(StateTexts.IsWorking)} z {_window.Tunnels.Count}\n", $"WG-Frog: {_window.Tunnels.Count(StateTexts.IsWorking)} of {_window.Tunnels.Count} active\n") + string.Join("\n", active.Select(t => $"{t.Profile.Name}: {StateTexts.Describe(t).Text}"));
        if (description.Length > 120) description = description[..119] + "…";   // Windows rejects a longer tooltip
        if (_icon.Text != description) _icon.Text = description;
        _popup?.RefreshState();
        if (u != null) foreach (TunnelProcess t in _window.Tunnels) Watch(t, u);
    }

    private void Watch(TunnelProcess t, AppSettings u)
    {
        if (!_watchers.TryGetValue(t, out TunnelWatcher? s)) _watchers[t] = s = new TunnelWatcher();
        string name = _window.IsLocked ? T("Tunel", "Tunnel") : t.Profile.Name;   // everyone in front of the screen can see the notification
        TunnelEvent z = s.Observe(t.View, Form.ActiveForm != null);
        switch (z)
        {
            case TunnelEvent.Lost or TunnelEvent.Failed when u.NotifyLost:
                string reason = t.View switch
                {
                    TunnelView.Error => _window.IsLocked ? "" : t.Error,
                    TunnelView.Hung => T("Proces tunelu się zawiesił, łączę ponownie.", "The tunnel process hung, reconnecting."),
                    _ => T("Serwer nie odpowiada", "The server is not responding") + (t.State is { SilentServer.Length: > 0 } m && !_window.IsLocked ? $": {m.SilentServer}." : "."),
                };
                Notify(z == TunnelEvent.Lost ? T($"{name}: połączenie zerwane", $"{name}: connection lost") : T($"{name}: nie połączono", $"{name}: not connected"), reason, true);
                break;
            case TunnelEvent.Restored when u.NotifyRestored:
                Notify(T($"{name}: połączenie wróciło", $"{name}: connection restored"), T("Serwer znowu odpowiada.", "The server is responding again."), false);
                break;
            case TunnelEvent.Connected when u.NotifyRestored:
                Notify(T($"{name}: połączono", $"{name}: connected"), T("Serwer odpowiedział.", "The server replied."), false);
                break;
        }
    }

    public void Notify(string title, string text, bool warning)
    {
        if (_taskbar == 0 || _attempts > 0) { _pendingMessage ??= (title, text, warning); return; }   // without the icon the notification would be lost
        _icon.ShowBalloonTip(5000, title, text.Length == 0 ? " " : text.Length > 250 ? text[..249] + "…" : text, warning ? ToolTipIcon.Warning : ToolTipIcon.Info);
    }

    private void ShowPopup()
    {
        _popup?.Close();
        _popup = new TrayPopup(_window, _show, _disconnectAll, _quit);
        _popup.FormClosed += (s, _) => { if (_popup == s) _popup = null; };
        Rectangle screen = Screen.FromPoint(Cursor.Position).WorkingArea;
        _popup.Location = new Point(Math.Clamp(Cursor.Position.X - _popup.Width / 2, screen.Left + S(12), Math.Max(screen.Left + S(12), screen.Right - _popup.Width - S(12))),
            Math.Clamp(Cursor.Position.Y - _popup.Height - S(12), screen.Top, Math.Max(screen.Top, screen.Bottom - _popup.Height - S(12))));
        _popup.Show();
        _popup.Activate();
    }

    public void ClosePopup() => _popup?.Close();

    private static readonly int[] IconSizes = [16, 20, 24, 28, 32, 40, 48];

    /// <summary>
    /// The sign of what the program does, not of the brand: all programs with the frog looked the same in the tray. The sizes are prepared separately,
    /// because shrinking a large image on the fly blurs it at 16 px.
    /// </summary>
    public static Bitmap StateImage(int state, int b)
    {
        var o = new Bitmap(b, b);
        using Graphics g = Graphics.FromImage(o);
        using (Bitmap tunnel = Look.LoadImage($"tunnel{(state == 0 ? "-gray" : "")}-{IconSizes.FirstOrDefault(r => r >= b, IconSizes[^1])}.png"))
            DrawPicture(g, tunnel, new Rectangle(0, 0, b, b));
        if (state != 2) return o;
        // Top right corner, so as not to cover the light in the tunnel.
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        float z = b * 0.54f;
        var k = new RectangleF(b - z - 0.5f, 0, z - 0.5f, z - 0.5f);
        using (var halo = new SolidBrush(Color.White)) g.FillEllipse(halo, k);
        k.Inflate(-b / 18f, -b / 18f);
        using (var back = new SolidBrush(Color.FromArgb(0xD9, 0x5A, 0x0B))) g.FillEllipse(back, k);
        using var p = new Pen(Color.White, Math.Max(1.4f, b / 12f));
        float x = k.X + k.Width / 2;
        g.DrawLine(p, x, k.Y + k.Height * 0.16f, x, k.Y + k.Height * 0.58f);
        g.DrawLine(p, x, k.Y + k.Height * 0.69f, x, k.Y + k.Height * 0.86f);
        return o;
    }

    private static Icon RenderIcon(int state)
    {
        using Bitmap o = StateImage(state, SystemInformation.SmallIconSize.Width);
        nint h = o.GetHicon();
        using Icon i = Icon.FromHandle(h);
        var backup = (Icon)i.Clone();
        _ = DestroyIcon(h);
        return backup;
    }

    public void Dispose()
    {
        _timer.Dispose();
        _popup?.Close();
        _icon.Visible = false;   // otherwise a dead icon stays until the mouse moves over it
        _icon.Dispose();
        foreach (Icon? i in _images) i?.Dispose();
    }

    [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)] private static partial nint FindWindow(string classGuid, string? title);
    [LibraryImport("user32.dll")] private static partial int DestroyIcon(nint icon);
    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)] private static partial uint RegisterWindowMessage(string name);
    [LibraryImport("user32.dll")] private static partial int ChangeWindowMessageFilter(uint message, uint flag);
    [LibraryImport("shell32.dll")] private static partial int Shell_NotifyIconGetRect(in NotifyIconIdentifier icon, out NativeRect where);
    [StructLayout(LayoutKind.Sequential)] private struct NotifyIconIdentifier { public uint Size; public nint Window; public uint Id; public Guid Guid; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int L, T, R, B; }
}

/// <summary>The popup above the icon: tunnels with switches. Disappears after a click elsewhere.</summary>
internal sealed class TrayPopup : Form
{
    private sealed class PopupRow : Control
    {
        private readonly TunnelProcess _t;
        private readonly ToggleSwitch _p;
        private string _state = "";

        public PopupRow(TunnelProcess t, IMainWindow window)
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            _t = t;
            _p = new ToggleSwitch(T("Tunel ", "Tunnel ") + t.Profile.Name, () => window.Toggle(t)) { BackdropColor = Surface };
            Controls.Add(_p);
            RefreshState();
        }

        public override Size GetPreferredSize(Size m) => new(m.Width, S(46));

        protected override void OnLayout(LayoutEventArgs e)
        {
            if (_p == null) return;
            Size r = _p.GetPreferredSize(Size.Empty);
            _p.SetBounds(Width - r.Width, (Height - r.Height) / 2, r.Width, r.Height);
        }

        public void RefreshState()
        {
            _p.Enabled = _t.Phase != TunnelPhase.Disconnecting;
            if (_p.Checked != _t.IsActive) _p.Checked = _t.IsActive;
            string s = StateTexts.Describe(_t).Text;
            if (s == _state) return;
            _state = s;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Surface);
            StateDescription s = StateTexts.Describe(_t);
            int available = _p.Left - S(8), badge = Math.Min(StateBadge.Width(s.Text, 12), available - S(60));
            int k = DrawString(g, _t.Profile.Name, F(14, 1), Ink, 0, 0, Height - 1, available - badge - S(8));
            StateBadge.Draw(g, s.Icon, s.Text, s.Color, s.Backdrop, k + S(8), (Height - S(24)) / 2, S(24), badge, 12);
            using var p = new Pen(Outline);
            g.DrawLine(p, 0, Height - 1, Width, Height - 1);
        }
    }

    private readonly StackLayout _rows = new() { Gap = 0 };

    public TrayPopup(IMainWindow window, Action show, Action disconnectAll, Action quit)
    {
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Surface;
        KeyPreview = true;
        Text = "WG-Frog";
        // With dozens of tunnels a full list is useless here: only the active and favorite ones stay.
        TunnelProcess[] list = window.IsLocked ? [] : window.Tunnels.Count <= 8 ? [.. window.Tunnels]
            : [.. window.Tunnels.Where(t => StateTexts.IsOn(t) || t.Profile.IsFavorite).OrderBy(t => !StateTexts.IsOn(t)).ThenBy(t => t.Profile.Name, StringComparer.CurrentCultureIgnoreCase)];
        foreach (TunnelProcess t in list) _rows.Controls.Add(new PopupRow(t, window));
        Control center = list.Length > 0 ? new ScrollArea(_rows) { BackColor = Surface, Tag = "fill" }
            : new TextLabel(window.IsLocked ? T("Program jest zablokowany. Podaj PIN albo hasło w jego oknie.", "The program is locked. Enter the PIN or password in its window.") : T("Nic nie jest włączone. Oznacz tunel gwiazdką na liście, a będzie go można włączyć stąd.", "Nothing is on. Mark a tunnel with a star in the list to turn it on from here."), 14, 0, Muted);
        void CloseThen(Action what) { Close(); what(); }
        var disconnect = new ActionButton(T("Rozłącz wszystkie", "Disconnect all"), () => CloseThen(disconnectAll)) { Enabled = window.Tunnels.Any(t => t.IsActive) };
        var content = new StackLayout(new RowLayout(new TextLabel("WG-Frog", 18, 2), new Spacer(), new TextLabel(T($"Pracują {window.Tunnels.Count(StateTexts.IsWorking)} z {window.Tunnels.Count}", $"Active: {window.Tunnels.Count(StateTexts.IsWorking)} of {window.Tunnels.Count}"), 13, 0, Muted)), center, disconnect,
            new RowLayout(new ActionButton(window.IsLocked ? T("Odblokuj…", "Unlock…") : T("Pokaż okno", "Show window"), () => CloseThen(show), ButtonKind.Primary), new Spacer(), new ActionButton(T("Zakończ", "Quit"), () => CloseThen(quit))))
        { Dock = DockStyle.Fill, Padding = new Padding(S(16)), Gap = 12 };
        content.Paint += (_, e) => { using var p = new Pen(Outline); e.Graphics.DrawRectangle(p, 0, 0, content.Width - 1, content.Height - 1); };
        Controls.Add(content);
        int height = Math.Min(list.Length, 8) * S(46);
        int w = S(366);
        ClientSize = new Size(w, content.GetPreferredSize(new Size(w, 0)).Height + height);   // a scrolled list does not report its height
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        Deactivate += (_, _) => { if (!IsDisposed && IsHandleCreated) BeginInvoke(Close); };
    }

    public void RefreshState()
    {
        foreach (PopupRow w in _rows.Controls) w.RefreshState();
    }
}
