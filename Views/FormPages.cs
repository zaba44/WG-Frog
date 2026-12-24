// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net;
using System.Reflection;
using FrogVXLAN.Ui;
using FrogVXLAN.Networking;
using FrogVXLAN.WireGuard;
using FrogVXLAN.Security;
using static FrogVXLAN.Ui.Look;

namespace FrogVXLAN.Views;

/// <summary>Adding and editing a tunnel: the WireGuard configuration and VXLAN as an extra.</summary>
internal sealed class TunnelEditPage : Page
{
    private readonly TunnelProfile _profile;
    private readonly bool _isNew;
    private readonly Func<string, bool> _isTaken;
    private readonly Action<TunnelProfile> _onSaved;
    private readonly Action _goBack;
    private readonly EditPermissions _permissions;
    private readonly OptionButton[] _overrideOptions;
    private readonly ActionButton _showButton;
    private List<string> _keys = [];
    private bool _keysShown;
    private readonly TextField _name, _text, _vtep, _vni, _port, _mtu, _bridge, _interface;
    private readonly CheckOption _atStart, _useVxlan, _routeOnlyVtep;
    private string _initial;

    /// <param name="isTaken">Whether another tunnel already has this name.</param>
    public TunnelEditPage(TunnelProfile? old, Func<string, bool> isTaken, EditPermissions permissions, Action<TunnelProfile> onSaved, Action goBack)
    {
        _isNew = old == null;
        (_profile, _isTaken, _permissions, _onSaved, _goBack) = (old ?? new TunnelProfile(), isTaken, permissions, onSaved, goBack);
        VxlanSettings v = _profile.Vxlan ?? new VxlanSettings();
        _name = new TextField(_profile.Name);
        _name.Inner.MaxLength = 32;
        _atStart = new CheckOption(T("Łącz przy starcie programu", "Connect when the program starts"), _profile.ConnectAtStart);
        _text = new TextField(_profile.HasWireGuard ? KeyMasking.Mask(_profile.ConfigText, out _keys) : "", 10, placeholder: "[Interface]\nPrivateKey = …\nAddress = …\n\n[Peer]\n…") { IsSecret = true };
        _showButton = new ActionButton(T("Pokaż klucze", "Show keys"), () => ShowKeys(!_keysShown));
        _showButton.Visible = _profile.HasWireGuard;
        _useVxlan = new CheckOption(T("Dołącz VXLAN", "Add VXLAN"), _profile.Vxlan != null);
        _vtep = new TextField(v.Vtep);
        _vni = new TextField(v.Vni.ToString());
        _port = new TextField(v.Port.ToString());
        _mtu = new TextField(v.Mtu.ToString());
        _bridge = new TextField(_profile.Bridge);
        _interface = new TextField(_profile.WireGuardInterface);
        _routeOnlyVtep = new CheckOption(T("Przez WireGuard przesyłaj tylko VXLAN, pomiń pozostałe AllowedIPs", "Send only VXLAN through WireGuard, skip other AllowedIPs"), _profile.RouteOnlyVtep);

        var vxlan = new Card(new ColumnLayout(Labeled(T("Adres routera w tunelu", "Router address in the tunnel"), _vtep), Labeled("VNI", _vni), Labeled(T("Port UDP", "UDP port"), _port),
            Labeled(T("MTU karty (0 = dobierz)", "Adapter MTU (0 = automatic)"), _mtu), Labeled(T("Most na MikroTiku", "Bridge on MikroTik"), _bridge), Labeled(T("WireGuard na MikroTiku", "WireGuard on MikroTik"), _interface)), _routeOnlyVtep);
        _useVxlan.CheckedChanged += (_, _) =>
        {
            vxlan.Skip(!_useVxlan.Checked);
            GuessRouter();
        };
        _text.Inner.Leave += (_, _) => GuessRouter();
        vxlan.Skip(!_useVxlan.Checked);

        _overrideOptions = [.. new[] { T("jak w ustawieniach", "as in settings"), T("zawsze pytaj", "always ask"), T("nie pytaj", "do not ask") }.Select((n, i) => new OptionButton(n, i == (int)(permissions.Override ?? 0)))];
        var overrides = new RowLayout([new TextLabel(T("PIN przy łączeniu i rozłączaniu:", "PIN for connecting and disconnecting:"), 14, 0, Muted), .. _overrideOptions]) { Gap = 16 };
        overrides.Skip(permissions.Override == null);

        BuildSheet(_isNew ? T("Dodaj tunel", "Add tunnel") : T("Zmień tunel", "Edit tunnel"), goBack,
            new ColumnLayout(Labeled(T("Nazwa", "Name"), _name), new StackLayout(_atStart) { Padding = new Padding(0, 0, 0, S(7)) }), overrides,
            new RowLayout(new TextLabel(T("Konfiguracja WireGuard", "WireGuard configuration"), 14, 1), new Spacer(), _showButton, new ActionButton(T("Wczytaj z pliku…", "Load from file…"), LoadFromFile)),
            _text, new TextLabel(T("Puste pole oznacza sam VXLAN, bez szyfrowania.", "An empty field means VXLAN only, without encryption."), 12, 0, Muted), _useVxlan, vxlan,
            new RowLayout(new Spacer(), new ActionButton(T("Anuluj", "Cancel"), goBack), new ActionButton(T("Zapisz", "Save"), Save, ButtonKind.Primary)));
        _initial = FormState;
    }

    private string FormState => string.Join('\u0001', _name.Value, ConfigText, _vtep.Value, _vni.Value, _port.Value, _mtu.Value, _bridge.Value, _interface.Value,
        _atStart.Checked, _useVxlan.Checked, _routeOnlyVtep.Checked, SelectedOverride);

    private ProtectionOverride SelectedOverride => (ProtectionOverride)Math.Max(0, Array.FindIndex(_overrideOptions, o => o.Checked));

    public override bool HasChanges => FormState != _initial;

    public override Page Recreate()
    {
        var s = new TunnelEditPage(_isNew ? null : _profile, _isTaken, _permissions, _onSaved, _goBack) { _initial = _initial };
        foreach (var (z, into) in new[] { (_name, s._name), (_text, s._text), (_vtep, s._vtep), (_vni, s._vni), (_port, s._port), (_mtu, s._mtu), (_bridge, s._bridge), (_interface, s._interface) })
            into.Value = z.Value;
        (s._keys, s._keysShown) = (_keys, _keysShown);
        s._showButton.SetText(_keysShown ? T("Ukryj klucze", "Hide keys") : T("Pokaż klucze", "Show keys"));
        s._showButton.Visible = _keys.Count > 0 || _keysShown;
        s._overrideOptions[(int)SelectedOverride].Checked = true;
        (s._atStart.Checked, s._useVxlan.Checked, s._routeOnlyVtep.Checked) = (_atStart.Checked, _useVxlan.Checked, _routeOnlyVtep.Checked);
        return s;
    }

    private string ConfigText => KeyMasking.Restore(_text.Value, _keys);

    /// <summary>Always, because a key may have been pasted or loaded from a file without "Show keys".</summary>
    public override void OnLocked()
    {
        ShowKeys(false);
        _showButton.Visible = _keys.Count > 0;
    }

    private void ShowKeys(bool shown)
    {
        if (shown && !_permissions.Keys()) return;
        string t = ConfigText;
        _keysShown = shown;
        _text.Value = shown ? t : KeyMasking.Mask(t, out _keys);
        _showButton.SetText(shown ? T("Ukryj klucze", "Hide keys") : T("Pokaż klucze", "Show keys"));
    }

    private void GuessRouter()
    {
        if (!_useVxlan.Checked || _vtep.Value.Length > 0) return;
        try { _vtep.Value = TunnelProfile.GuessVtep(WireGuardConfig.Parse(ConfigText)); }
        catch (FormatException) { /* there is no configuration yet; saving will show the error */ }
    }

    private void LoadFromFile()
    {
        using var d = new OpenFileDialog { Filter = T("Konfiguracja WireGuard (*.conf)|*.conf|Wszystkie pliki|*.*", "WireGuard configuration (*.conf)|*.conf|All files|*.*") };
        if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
        try { _text.Value = File.ReadAllText(d.FileName).ReplaceLineEndings("\r\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { QuestionDialog.ShowWarning(this, e.Message); return; }
        if (_name.Value.Length == 0) _name.Value = Path.GetFileNameWithoutExtension(d.FileName);
        GuessRouter();
    }

    private void Save()
    {
        string name = _name.Value.Trim(), text = ConfigText;
        VxlanSettings? v = null;
        if (_useVxlan.Checked)
        {
            if (!uint.TryParse(_vni.Value, out uint vni)) vni = 0;   // the check below rejects zero, with the right message
            if (!int.TryParse(_port.Value, out int port)) port = 0;
            if (!int.TryParse(_mtu.Value, out int mtu)) mtu = -1;
            v = new() { Vtep = _vtep.Value.Trim(), Vni = vni, Port = port, Mtu = mtu };
        }
        if (_isTaken(name)) { QuestionDialog.ShowWarning(this, T("Tunel o tej nazwie już jest.", "A tunnel with this name already exists.")); return; }
        if (TunnelProfile.Validate(name, text, v) is { } error) { QuestionDialog.ShowWarning(this, error); return; }
        if (!_permissions.Changes() || !_permissions.SetOverride(_profile.Id, SelectedOverride) || _atStart.Checked && !_profile.ConnectAtStart && !_permissions.Autostart(_profile.Id)) return;
        try { _profile.ConfigText = text; }
        catch (System.Security.Cryptography.CryptographicException e) { QuestionDialog.ShowWarning(this, T("Windows nie zaszyfrował klucza: ", "Windows could not encrypt the key: ") + e.Message); return; }
        _profile.Name = name;
        _profile.Vxlan = v;
        _profile.RouteOnlyVtep = _routeOnlyVtep.Checked;
        _profile.Bridge = _bridge.Value.Trim();
        _profile.WireGuardInterface = _interface.Value.Trim();
        _profile.ConnectAtStart = _atStart.Checked;
        _onSaved(_profile);
    }
}

/// <summary>The configuration of an active tunnel. It cannot be changed then, but it can be viewed and copied.</summary>
internal sealed class PreviewPage : Page
{
    private readonly (string Name, string Text, EditPermissions Permissions, Action GoBack) _d;
    private readonly TextField _field;
    private readonly ActionButton _showButton;
    private bool _keysShown;

    public PreviewPage(string name, string text, EditPermissions permissions, Action goBack)
    {
        _d = (name, text, permissions, goBack);
        _field = new TextField("", 16, readOnly: true) { IsSecret = true };
        _field.Inner.AccessibleName = T("Konfiguracja WireGuard", "WireGuard configuration");
        _showButton = new ActionButton(T("Pokaż klucze", "Show keys"), () => { if (_keysShown || _d.Permissions.Keys()) ShowKeys(!_keysShown); });
        ActionButton? copy = null;
        copy = new ActionButton(T("Kopiuj", "Copy"), () =>
        {
            try { CopySecret(_field.Value); copy!.SetText(T("Skopiowano", "Copied")); }
            catch (System.Runtime.InteropServices.ExternalException) { _field.Inner.SelectAll(); _field.Inner.Focus(); }   // clipboard used by another program
        }, ButtonKind.Normal, Glyph.Copy);
        BuildSheet(T("Konfiguracja · ", "Configuration · ") + name, goBack, new RowLayout(new TextLabel(T("Tunel jest włączony. Żeby coś zmienić, najpierw go rozłącz.", "The tunnel is on. Disconnect it first to make changes."), 14, 0, Muted), new Spacer(), _showButton, copy), _field);
        ShowKeys(false);
    }

    public override void OnLocked() => ShowKeys(false);

    private void ShowKeys(bool shown)
    {
        _keysShown = shown;
        _field.Value = shown ? _d.Text.ReplaceLineEndings("\r\n") : KeyMasking.Mask(_d.Text, out _);
        _showButton.SetText(shown ? T("Ukryj klucze", "Hide keys") : T("Pokaż klucze", "Show keys"));
    }

    public override Page Recreate()
    {
        var s = new PreviewPage(_d.Name, _d.Text, _d.Permissions, _d.GoBack);
        s.ShowKeys(_keysShown);
        return s;
    }
}

internal enum CollisionDecision { DisconnectOthers, HostsOnly, Anyway }

/// <summary>The new tunnel's networks overlap something already running. Asks what to do about it.</summary>
internal sealed class CollisionPage : Page
{
    private readonly (string Name, List<RouteCollision> Collisions, List<IPAddress> Suggestions, Func<List<IPAddress>, string?> Validate, bool WholeNetwork) _data;
    private readonly TaskCompletionSource<(CollisionDecision, List<IPAddress>)?> _result;
    private readonly OptionButton _disconnect, _addresses, _anyway;
    private readonly TextField _list;

    /// <summary>Null = the user gave up.</summary>
    public Task<(CollisionDecision Decision, List<IPAddress> Addresses)?> Result => _result.Task;

    /// <param name="validate">Returns an error description for the entered addresses, or null.</param>
    /// <param name="wholeNetwork">Initially select the whole network through the tunnel.</param>
    public CollisionPage(string name, List<RouteCollision> collisions, List<IPAddress> suggestions, Func<List<IPAddress>, string?> validate, bool wholeNetwork)
        : this((name, collisions, suggestions, validate, wholeNetwork), new(TaskCreationOptions.RunContinuationsAsynchronously)) { }

    private CollisionPage((string Name, List<RouteCollision> Collisions, List<IPAddress> Suggestions, Func<List<IPAddress>, string?> Validate, bool WholeNetwork) data, TaskCompletionSource<(CollisionDecision, List<IPAddress>)?> result)
    {
        (_data, _result) = (data, result);
        string[] others = [.. data.Collisions.Select(k => k.Occupied.Adapter).Distinct().Select(RouteCollisions.WithoutPrefix)];
        bool canDisconnect = data.Collisions.All(k => k.CanDisconnect), local = data.Collisions.All(k => k.WithLocalNetwork);
        _addresses = new OptionButton(local ? T("Przez tunel kieruj tylko te adresy (/32):", "Send only these addresses (/32) through the tunnel:") : T($"Zostaw oba. Przez „{data.Name}” kieruj tylko te adresy (/32):", $"Keep both. Send only these addresses (/32) through “{data.Name}”:"), !data.WholeNetwork);   // a running tunnel is disconnected only by a deliberate choice
        _disconnect = new OptionButton(canDisconnect ? T($"Rozłącz {string.Join(", ", others.Select(i => $"„{i}”"))} i połącz „{data.Name}”", $"Disconnect {string.Join(", ", others.Select(i => $"“{i}”"))} and connect “{data.Name}”") : T("Rozłącz drugą stronę (niemożliwe, to nie tylko tunele WireGuard)", "Disconnect the other side (not possible, it is not only WireGuard tunnels)")) { Enabled = canDisconnect };
        _anyway = new OptionButton(local ? T("Całą sieć przez tunel, jak w aplikacji WireGuard", "The whole network through the tunnel, as in the WireGuard app") : T("Połącz mimo to", "Connect anyway"), data.WholeNetwork);
        _list = new TextField(string.Join("\r\n", data.Suggestions), 4);
        _list.Inner.AccessibleName = T("Adresy, po jednym w wierszu", "Addresses, one per line");
        _list.Inner.Enter += (_, _) => _addresses.Checked = true;
        static TextLabel O(string t) => new(t, 12, 0, Muted);
        // The options must lie directly in one panel: in separate ones Windows would treat them as separate choices.
        Control[] choice = local
            ? [_anyway, O(T("Urządzenia o tych adresach podłączone lokalnie mogą być niedostępne, dopóki tunel działa. Program zapamięta ten wybór i następnym razem nie zapyta.", "Local devices with these addresses may be unreachable while the tunnel is on. The program remembers this choice and will not ask next time.")),
                _addresses, _list, O(T("Jeden adres w wierszu. Reszta tej sieci zostaje na karcie sieciowej.", "One address per line. The rest of this network stays on the network adapter."))]
            : [_addresses, _list, O(T("Jeden adres w wierszu. Ten wybór nie rozłącza niczego.", "One address per line. This choice does not disconnect anything.")), _disconnect, _anyway];
        BuildSheet(T("Sieci się pokrywają", "Networks overlap"), GiveUp, [new TextLabel(string.Join("\n\n", data.Collisions.Select(k => k.Description)), 14, 0, Muted), .. choice,
            new RowLayout(new Spacer(), new ActionButton(T("Anuluj", "Cancel"), GiveUp), new ActionButton(T("Połącz", "Connect"), Submit, ButtonKind.Primary))]);
    }

    public override Page Recreate()
    {
        var s = new CollisionPage(_data, _result);
        s._list.Value = _list.Value;
        (s._addresses.Checked, s._disconnect.Checked, s._anyway.Checked) = (_addresses.Checked, _disconnect.Checked, _anyway.Checked);
        return s;
    }

    private void GiveUp() => _result.TrySetResult(null);
    public override void OnAbandoned() => GiveUp();

    private void Submit()
    {
        if (!_addresses.Checked) { _result.TrySetResult((_disconnect.Checked ? CollisionDecision.DisconnectOthers : CollisionDecision.Anyway, [])); return; }
        var list = new List<IPAddress>();
        string? error = null;
        foreach (string s in _list.Value.Split(['\r', '\n', ',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            string a = s.EndsWith("/32") ? s[..^3] : s;
            if (IPAddress.TryParse(a, out IPAddress? ip) && ip.ToString().Equals(a, StringComparison.OrdinalIgnoreCase)) list.Add(ip);
            else { error = T($"„{s}” nie jest adresem IP.", $"“{s}” is not an IP address."); break; }
        }
        if (error == null && list.Count == 0) error = T("Wpisz co najmniej jeden adres.", "Enter at least one address.");
        if ((error ?? _data.Validate(list)) is { } b) QuestionDialog.ShowWarning(this, b);
        else _result.TrySetResult((CollisionDecision.HostsOnly, list));
    }
}

/// <summary>Commands ready to paste into the MikroTik terminal, and commands that undo them.</summary>
internal sealed class MikroTikPage : Page
{
    private readonly (string Name, string Bridge, string Add, string Undo, Action GoBack) _d;

    public MikroTikPage(string name, string bridge, string add, string undo, Action goBack)
    {
        _d = (name, bridge, add, undo, goBack);
        BuildSheet("MikroTik · " + name, goBack, [
            new TextLabel(T($"Wklej w terminalu routera. VXLAN trafi do mostu „{bridge}”, sprawdź najpierw tę nazwę. Klient WireGuard musi już być na routerze.", $"Paste into the router's terminal. VXLAN will join the bridge “{bridge}”, so check that name first. The WireGuard client must already exist on the router."), 14, 0, Muted),
            .. Section(T("Włączenie VXLAN-u", "Turning VXLAN on"), add, 12), .. Section(T("Cofnięcie tych zmian", "Undoing these changes"), undo, 5)]);
    }

    public override Page Recreate() => new MikroTikPage(_d.Name, _d.Bridge, _d.Add, _d.Undo, _d.GoBack);

    private static Control[] Section(string title, string text, int lines)
    {
        var field = new TextField(text.TrimEnd(), lines, readOnly: true);
        ActionButton? copy = null;
        copy = new ActionButton(T("Kopiuj", "Copy"), () =>
        {
            try { Clipboard.SetText(text); copy!.SetText(T("Skopiowano", "Copied")); }
            catch (System.Runtime.InteropServices.ExternalException) { field.Inner.SelectAll(); field.Inner.Focus(); }   // clipboard used by another program
        }, ButtonKind.Normal, Glyph.Copy);
        return [new RowLayout(new TextLabel(title, 15, 2), new Spacer(), copy), field];
    }
}

internal sealed class SettingsPage : Page
{
    /// <summary>What the settings can ask the window to do.</summary>
    internal interface ISettingsHost
    {
        AppSettings Settings { get; }
        bool StartsWithWindows { get; }
        bool HasAdapter { get; }
        bool IsAdapterBusy { get; }
        bool IsBusy { get; }
        TunnelProcessInfo? SelectedInfo { get; }
        List<string> AppTunnels { get; }
        void SetStartWithWindows(bool enable);
        void SettingsChanged(bool theme);
        void ChangeAdapter(bool create);
        void KillSelected();
        void KillAll();
        void StopAppTunnel(string name);
        void ShowSecurity();
        void ShowNetworks();
        bool HasService { get; }
        string ServiceText { get; }
        void RemoveService();
        void GoBack();
    }

    /// <summary>The switch between the parts of the settings.</summary>
    internal static Control Tabs(int selectedTab, Action general, Action networks, Action security) =>
        new RowLayout(new ActionButton(T("Ogólne", "General"), general, ButtonKind.Filter) { IsSelected = selectedTab == 0 }, new ActionButton(T("Zaufane sieci", "Trusted networks"), networks, ButtonKind.Filter) { IsSelected = selectedTab == 1 },
            new ActionButton(T("Zabezpieczenia", "Security"), security, ButtonKind.Filter) { IsSelected = selectedTab == 2 }) { Gap = 6 };

    internal sealed record TunnelProcessInfo(string Name, bool IsActive);

    private readonly ISettingsHost _window;
    private readonly CheckOption _withWindows;
    private readonly TextLabel _adapterLabel, _nothingSelected, _service;
    private readonly ActionButton _changeAdapterButton, _killSelectedButton, _removeServiceButton;
    private readonly StackLayout _appTunnels = new() { Gap = 8 };
    private string _appTunnelsKey = "?";
    private bool _refreshing;
    private int _tick;

    public SettingsPage(ISettingsHost window)
    {
        _window = window;
        AppSettings u = window.Settings;
        _withWindows = new CheckOption(T("Uruchamiaj po zalogowaniu do Windows", "Start after signing in to Windows"), window.StartsWithWindows);
        _withWindows.CheckedChanged += (_, _) => { if (!_refreshing) window.SetStartWithWindows(_withWindows.Checked); };
        CheckOption P(string text, bool exists, Action<bool> apply)
        {
            var p = new CheckOption(text, exists);
            p.CheckedChanged += (_, _) => { apply(p.Checked); window.SettingsChanged(false); };
            return p;
        }
        OptionButton M(string text, AppTheme m)
        {
            var o = new OptionButton(text, u.Theme == m);
            // BeginInvoke, because a theme change rebuilds this page and we are inside its control's handler
            o.CheckedChanged += (_, _) => { if (o.Checked) BeginInvoke(() => { u.Theme = m; window.SettingsChanged(true); }); };
            return o;
        }
        OptionButton J(string text, AppLanguage j)
        {
            var o = new OptionButton(text, u.Language == j);
            o.CheckedChanged += (_, _) => { if (o.Checked) BeginInvoke(() => { Language.SetLanguage(u.Language = j); window.SettingsChanged(true); }); };
            return o;
        }
        _adapterLabel = new TextLabel("", 14, 1);
        _changeAdapterButton = new ActionButton(T("Załóż kartę", "Create adapter"), () => window.ChangeAdapter(!window.HasAdapter));
        _killSelectedButton = new ActionButton(T("Zakończ wybrany siłą", "Kill selected"), window.KillSelected);
        _nothingSelected = new TextLabel("", 12, 0, Muted);
        _service = new TextLabel("", 13, 0, Muted);
        _removeServiceButton = new ActionButton(T("Usuń usługę…", "Remove service…"), window.RemoveService);
        Assembly a = Assembly.GetExecutingAssembly();
        BuildSheet(T("Ustawienia", "Settings"), window.GoBack, Tabs(0, () => { }, window.ShowNetworks, window.ShowSecurity),
            new TextLabel(T("Uruchamianie i powiadomienia", "Startup and notifications"), 15, 2),
            new StackLayout(_withWindows, P(T("Po starcie z Windows pokaż tylko ikonę przy zegarze", "When started with Windows, show only the tray icon"), u.StartHidden, x => u.StartHidden = x),
                P(T("Krzyżyk chowa okno do ikony przy zegarze", "The X button hides the window to the tray"), u.CloseHides, x => u.CloseHides = x),
                P(T("Powiadom o zerwaniu połączenia", "Notify when a connection is lost"), u.NotifyLost, x => u.NotifyLost = x),
                P(T("Powiadom o powrocie połączenia", "Notify when a connection is restored"), u.NotifyRestored, x => u.NotifyRestored = x),
                P(T("Sprawdzaj raz dziennie na GitHubie, czy jest nowa wersja (niczego nie pobiera)", "Check GitHub once a day for a new version (downloads nothing)"), !u.SkipUpdateCheck, x => u.SkipUpdateCheck = !x)) { Gap = 8 },
            new TextLabel(T("Które tunele mają się wtedy łączyć, zaznaczasz przy tunelu: „Łącz przy starcie”.", "Choose which tunnels connect then with “Connect at startup” on each tunnel."), 13, 0, Muted),
            new TextLabel(T("Usługa: tunele przed zalogowaniem", "Service: tunnels before sign-in"), 15, 2), _service, new RowLayout(_removeServiceButton),
            new TextLabel(T("Wygląd", "Appearance"), 15, 2), new RowLayout(M(T("Jak Windows", "Same as Windows"), AppTheme.FollowWindows), M(T("Jasny", "Light"), AppTheme.Light), M(T("Ciemny", "Dark"), AppTheme.Dark)) { Gap = 20 },
            new TextLabel(T("Język", "Language"), 15, 2), new RowLayout(J(T("Jak Windows", "Same as Windows"), AppLanguage.FollowWindows), J("Polski", AppLanguage.Polish), J("English", AppLanguage.English)) { Gap = 20 },
            new TextLabel(T("Karta VXLAN", "VXLAN adapter"), 15, 2), new RowLayout(_adapterLabel, new Spacer(), _changeAdapterButton),
            new TextLabel(T("Karta jest jedna, więc VXLAN działa w jednym tunelu naraz. Sam WireGuard jej nie potrzebuje.", "There is only one adapter, so VXLAN works in one tunnel at a time. WireGuard alone does not need it."), 13, 0, Muted),
            new TextLabel(T("Gdy coś się zawiesi", "If something hangs"), 15, 2), new RowLayout(_killSelectedButton, new ActionButton(T("Zakończ wszystkie siłą", "Kill all"), window.KillAll)), _nothingSelected, _appTunnels,
            new TextLabel(T("O programie", "About"), 15, 2),
            new TextLabel($"{Application.ProductName} {Application.ProductVersion.Split('+')[0]}. {T("Klient WireGuard dla Windows z VXLAN-em jako dodatkiem", "WireGuard client for Windows with optional VXLAN")}.\n{a.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright}\n" +
                T("Wolne oprogramowanie na licencji GNU GPL 3, bez żadnej gwarancji. Kod i oryginalna wersja: ", "Free software under the GNU GPL 3, without any warranty. Source code and original version: ") + "github.com/zaba44/WG-Frog\n\n" +
                T("Tunel: biblioteka wireguard.dll, © WireGuard LLC. To nie jest oficjalny program projektu WireGuard.\nKarta VXLAN: sterownik TAP-Windows6, © OpenVPN, licencja GPL v2, github.com/OpenVPN/tap-windows6", "Tunnel: wireguard.dll library, © WireGuard LLC. This is not an official WireGuard project program.\nVXLAN adapter: TAP-Windows6 driver, © OpenVPN, GPL v2, github.com/OpenVPN/tap-windows6"), 13, 0, Muted));
        RefreshState();
    }

    public override Page Recreate() => new SettingsPage(_window);

    public override void RefreshState()
    {
        if (_tick++ % 3 != 0 && !_window.IsBusy) return;   // the adapter and services do not change every second, and asking for them costs time
        bool exists = _window.HasAdapter;
        _adapterLabel.SetText(exists ? T("Założona", "Installed") : T("Nie ma jej w Windows", "Not present in Windows"));
        _changeAdapterButton.SetText(exists ? T("Usuń kartę", "Remove adapter") : T("Załóż kartę", "Create adapter"));
        _changeAdapterButton.Enabled = !_window.IsBusy && !(exists && _window.IsAdapterBusy);
        _service.SetText(_window.ServiceText);
        _removeServiceButton.Enabled = _window.HasService && !_window.IsBusy;
        TunnelProcessInfo? w = _window.SelectedInfo;
        _killSelectedButton.Enabled = w is { IsActive: true };
        _nothingSelected.SetText(w == null ? T("Nie ma żadnego tunelu.", "There are no tunnels.") : w.IsActive ? T($"Wybrany tunel: „{w.Name}”.", $"Selected tunnel: “{w.Name}”.") : T($"Wybrany tunel „{w.Name}” nie jest włączony.", $"The selected tunnel “{w.Name}” is not on."));
        _refreshing = true;
        _withWindows.Checked = _window.StartsWithWindows;
        _refreshing = false;

        List<string> others = _window.AppTunnels;
        string now = string.Join('|', others);
        if (now == _appTunnelsKey) return;
        _appTunnelsKey = now;
        foreach (Control c in _appTunnels.Controls.Cast<Control>().ToArray()) c.Dispose();
        _appTunnels.Controls.Add(new TextLabel(others.Count == 0 ? T("Aplikacja WireGuard nie ma teraz włączonych tuneli.", "The WireGuard app has no active tunnels right now.") : T("Tunele włączone w aplikacji WireGuard:", "Tunnels active in the WireGuard app:"), 13, 0, Muted));
        if (others.Count > 0) _appTunnels.Controls.Add(new RowLayout([.. others.Select(n => new ActionButton(T($"Zatrzymaj „{n}”", $"Stop “{n}”"), () => _window.StopAppTunnel(n)))]));
        LayoutPanel.Relayout(_appTunnels);
    }

    public void RefreshNow()
    {
        _tick = 0;
        RefreshState();
    }
}
