// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Ui;
using FrogVXLAN.Processes;
using FrogVXLAN.Security;
using static FrogVXLAN.Ui.Look;

namespace FrogVXLAN.Views;

/// <summary>One page of the main window. A theme or scale change creates it again, so it can return a copy of itself.</summary>
internal abstract class Page : Panel
{
    protected Page()
    {
        Dock = DockStyle.Fill;
        BackColor = Backdrop;
    }

    /// <summary>The same page with the same typed text, built for the current colors and scale.</summary>
    public abstract Page Recreate();

    /// <summary>Called every second and after every change.</summary>
    public virtual void RefreshState() { }

    /// <summary>Whether typed changes would be lost on leaving.</summary>
    public virtual bool HasChanges => false;

    /// <summary>The user went to another page without confirming.</summary>
    public virtual void OnAbandoned() { }

    /// <summary>The program has just locked itself: revealed keys must not stay on the screen.</summary>
    public virtual void OnLocked() { }

    protected void BuildSheet(string title, Action goBack, params Control[] content)
    {
        var adapter = new Card([new RowLayout(new TextLabel(title, 26, 2) { Ellipsis = true }, new Spacer(), new ActionButton(T("Wróć", "Back"), goBack)), .. content]) { Gap = 14 };
        Controls.Add(new ScrollArea(adapter, 780) { Dock = DockStyle.Fill, Padding = new Padding(S(20)) });
    }

    protected static Control Labeled(string description, Control field)
    {
        field.AccessibleName = description;
        if (field is TextField p) p.Inner.AccessibleName = description;
        return new StackLayout(new TextLabel(description), field) { Gap = 5 };
    }
}

/// <summary>PIN questions asked by the configuration pages.</summary>
/// <param name="Override">The tunnel's own rule; null = there is no master password, so there is nothing to set.</param>
internal sealed record EditPermissions(Func<bool> Keys, Func<bool> Changes, ProtectionOverride? Override, Func<Guid, ProtectionOverride, bool> SetOverride, Func<Guid, bool> Autostart);

internal sealed record StateDescription(string Text, Glyph Icon, Color Color, Color Backdrop);

internal static class StateTexts
{
    public static StateDescription Describe(TunnelProcess t) => t.View switch
    {
        TunnelView.Connected when t.CollisionText.Length > 0 => Warning(T("Sieci się pokrywają", "Networks overlap")),
        TunnelView.Connected => new(T("Połączony", "Connected"), Glyph.Check, Good, GoodBackdrop),
        TunnelView.Idle => new(T("Bezczynny", "Idle"), Glyph.Clock, Muted, Look.Backdrop),
        TunnelView.Connecting => new(T("Łączę…", "Connecting…"), Glyph.Clock, Accent, Highlight),
        TunnelView.Disconnecting => new(T("Rozłączam…", "Disconnecting…"), Glyph.Clock, Muted, Look.Backdrop),
        TunnelView.NotResponding => Warning(T("Serwer nie odpowiada", "Server not responding")),
        TunnelView.Hung => Warning(T("Zawiesił się, łączę ponownie", "Hung, reconnecting")),
        TunnelView.Error => Warning(T("Nie połączono", "Not connected")),
        TunnelView.VxlanOnly => Warning(T("Bez szyfrowania", "Not encrypted")),
        _ when t.TrustedNow.Length > 0 => new(T("Zaufana sieć", "Trusted network"), Glyph.Check, Muted, Look.Backdrop),
        _ => new(T("Rozłączony", "Disconnected"), Glyph.Dash, Muted, Look.Backdrop),
    };

    private static StateDescription Warning(string t) => new(t, Glyph.Warning, Warn, WarnBackdrop);

    public static bool HasProblem(TunnelProcess t) => t.View is TunnelView.NotResponding or TunnelView.Hung or TunnelView.Error || t.IsActive && t.CollisionText.Length > 0;

    /// <summary>On and without problems. An idle tunnel works too, there is just no traffic at the moment.</summary>
    public static bool IsWorking(TunnelProcess t) => t.View is TunnelView.Connected or TunnelView.Idle or TunnelView.VxlanOnly && !HasProblem(t);

    /// <summary>A tunnel that belongs at the top: active, or one that failed to turn on.</summary>
    public static bool IsOn(TunnelProcess t) => t.IsActive || t.View == TunnelView.Error;

    public static string VxlanText(TunnelProcess t) => t.VxlanWorks ? T("działa", "working") : T("czeka", "waiting");

    public static string Duration(long s) => s < 60 ? $"{s} s" : s < 3600 ? $"{s / 60} min" : s < 86400 ? T($"{s / 3600} godz. {s / 60 % 60} min", $"{s / 3600} h {s / 60 % 60} min") : T($"{s / 3600} godz.", $"{s / 3600} h");

    public static string Since(TunnelProcess t) => t.Since is not { } o || !t.IsActive || t.View == TunnelView.Connecting ? "" : o.Date == DateTime.Today ? T($"od {o:HH:mm}", $"since {o:HH:mm}") : T($"od {o:d.MM HH:mm}", $"since {o:yyyy-MM-dd HH:mm}");

    public static string Bytes(double b) => b switch
    {
        < 1024 => $"{b:N0} B",
        < 1 << 20 => $"{b / 1024:N1} KB",
        < 1 << 30 => $"{b / 1048576:N1} MB",
        _ => $"{b / 1073741824:N2} GB",
    };
}

internal enum ListFilter { All, Active, Favorites }

/// <summary>What the pages can ask the window to do.</summary>
internal interface IMainWindow
{
    IReadOnlyList<TunnelProcess> Tunnels { get; }
    TunnelProcess? SelectedTunnel { get; set; }
    bool IsBusy { get; }
    bool IsLocked { get; }
    bool DetailsExpanded { get; set; }
    string LogText { get; }
    void Toggle(TunnelProcess t);
    void Add();
    void Import();
    void TakeOverFolder();
    void Export();
    void SaveConf(TunnelProcess t);
    void CopyConfig(TunnelProcess t);
    void Edit(TunnelProcess t);
    void Remove(TunnelProcess t);
    void MikroTik(TunnelProcess t);
    void ResolveCollision(TunnelProcess t);
    void SetAutoConnect(TunnelProcess t, bool connect);
    void SetBeforeSignIn(TunnelProcess t, bool enable);
    void EditNetworks(TunnelProcess t);
    string NetworkNames(TunnelProcess t);
    void SetFavorite(TunnelProcess t, bool favorite);
    void DisconnectAll();

    /// <summary>Null = none, or nobody has checked yet.</summary>
    Version? NewVersion { get; }
    void ShowNewVersion();
    ListFilter Filter { get; set; }
    string SearchText { get; set; }
    bool DetailedList { get; set; }
}
