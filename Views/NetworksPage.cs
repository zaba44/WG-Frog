// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Ui;
using FrogVXLAN.Networking;
using static FrogVXLAN.Ui.Look;

namespace FrogVXLAN.Views;

/// <summary>Remembering networks. Without a tunnel it is a settings tab with a list; with one, the choice of networks in which it is disconnected.</summary>
internal sealed class NetworksPage : Page
{
    internal interface INetworksHost
    {
        IReadOnlyList<TrustedNetwork> Trusted { get; }

        /// <summary>Null = still checking.</summary>
        IReadOnlyList<NetworkPlace>? CurrentPlaces { get; }
        string TunnelsUsing(TrustedNetwork s);
        TrustedNetwork? Remember(NetworkPlace m, string name, bool byWifi);
        bool Forget(TrustedNetwork s);
        void ShowGeneral();
        void ShowSecurity();
        void GoBack();
    }

    private readonly INetworksHost _window;
    private readonly Action<List<Guid>>? _save;
    private readonly HashSet<Guid> _selected, _initial;
    private readonly StackLayout _savedList = new() { Gap = 8 }, _current = new() { Gap = 10 };
    private string _drawnKey = "";
    private (TextField Name, CheckOption Wifi, NetworkPlace M)[] _forms = [];

    /// <summary>Null = the settings tab.</summary>
    public string? Tunnel { get; }

    public NetworksPage(INetworksHost window, string? tunnel = null, IEnumerable<Guid>? selected = null, Action<List<Guid>>? save = null)
    {
        (_window, Tunnel, _save) = (window, tunnel, save);
        _selected = [.. selected ?? []];
        _initial = [.. _selected];
        static TextLabel O(string t) => new(t, 13, 0, Muted);
        Control[] rest = [new TextLabel(T("Gdzie jestem teraz", "Where I am now"), 15, 2), _current,
            O(T("Sieć poznaję po routerze: jego numerze MAC i adresie. Działa to tak samo po kablu i po Wi-Fi. Jeśli w firmie kabel i Wi-Fi mają różne adresy, zapamiętaj je osobno.", "A network is recognised by its router: the MAC and IP address. It works the same over cable and Wi-Fi. If cable and Wi-Fi at work use different addresses, save both.")),
            O(T("Taki znak da się podrobić. Tunelu, który ma chronić ruch w obcych sieciach, lepiej tak nie ustawiać.", "This can be faked. Better not to use it for a tunnel that should protect traffic on untrusted networks."))];
        if (tunnel == null)
            BuildSheet(T("Ustawienia", "Settings"), window.GoBack, [SettingsPage.Tabs(1, window.ShowGeneral, () => { }, window.ShowSecurity),
                O(T("W zaufanej sieci, na przykład w firmie, tunel do niej jest zbędny. Wybrane tunele same się w niej rozłączą, a poza nią połączą. ", "On a trusted network, for example at work, a tunnel to that place is not needed. The chosen tunnels disconnect there and connect everywhere else. ") +
                  T("Przy tunelu zaznacz „Łącz przy starcie” albo „Przed zalogowaniem” i kliknij „Zaufane sieci…”.", "On a tunnel, turn on “Connect at startup” or “Before sign-in” and click “Trusted networks…”.")),
                new TextLabel(T("Zapamiętane sieci", "Saved networks"), 15, 2), _savedList, .. rest]);
        else
            BuildSheet(T($"Zaufane sieci: {tunnel}", $"Trusted networks: {tunnel}"), window.GoBack, [O(T("W zaznaczonych sieciach ten tunel sam się rozłączy, a poza nimi połączy. Gdy połączysz go lub rozłączysz ręcznie, zostanie tak, aż wejdziesz do takiej sieci albo z niej wyjdziesz.", "This tunnel disconnects automatically on the selected networks and connects outside them. If you connect or disconnect it manually, it stays that way until you enter or leave such a network.")),
                new TextLabel(T("Rozłączaj, gdy jestem w sieci", "Disconnect when I am on"), 15, 2), _savedList, .. rest,
                new RowLayout(new Spacer(), new ActionButton(T("Anuluj", "Cancel"), window.GoBack), new ActionButton(T("Zapisz", "Save"), () => _save!([.. _selected]), ButtonKind.Primary))]);
        RefreshState();
    }

    public override bool HasChanges => !_selected.SetEquals(_initial);

    public override Page Recreate()
    {
        var s = new NetworksPage(_window, Tunnel, _initial, _save);
        s._selected.Clear();
        s._selected.UnionWith(_selected);
        s._drawnKey = "";
        s.RefreshState();
        foreach (var f in _forms)
            if (Array.Find(s._forms, x => x.M == f.M) is { Name: not null } n) (n.Name.Value, n.Wifi.Checked) = (f.Name.Value, f.Wifi.Checked);
        return s;
    }

    public override void RefreshState()
    {
        string key = string.Join('|', _window.Trusted.Select(s => s.Id)) + "/" + (_window.CurrentPlaces == null ? "?" : string.Join('|', _window.CurrentPlaces));
        if (key == _drawnKey) return;   // do not wipe the name while it is being typed
        _drawnKey = key;
        DisposeChildren(_savedList);
        DisposeChildren(_current);

        foreach (TrustedNetwork s in _window.Trusted)
        {
            string description = s.Description + (_window.CurrentPlaces?.Any(s.Matches) == true ? T(" · jesteś w niej teraz", " · you are on it now") : "");
            if (Tunnel == null)
            {
                string tunnels = _window.TunnelsUsing(s);
                _savedList.Controls.Add(new RowLayout(new StackLayout(new TextLabel(s.Name, 14, 1), new TextLabel(description, 12, 0, Muted), new TextLabel(tunnels.Length > 0 ? T("Rozłącza: ", "Disconnects: ") + tunnels : T("Nie wybrano jej przy żadnym tunelu.", "Not selected for any tunnel."), 12, 0, Muted)) { Gap = 2 },
                    new Spacer(), new ActionButton(T("Zapomnij", "Forget"), () => BeginInvoke(() => { if (_window.Forget(s)) RefreshState(); }))));
                continue;
            }
            var field = new CheckOption(s.Name, _selected.Contains(s.Id));
            field.CheckedChanged += (_, _) => { if (field.Checked) _selected.Add(s.Id); else _selected.Remove(s.Id); };
            _savedList.Controls.Add(new StackLayout(field, new TextLabel(description, 12, 0, Muted)) { Gap = 2 });
        }
        if (_window.Trusted.Count == 0) _savedList.Controls.Add(new TextLabel(T("Nie ma jeszcze żadnej. Dodasz ją poniżej, gdy będziesz na miejscu.", "None yet. You can add one below when you are there."), 13, 0, Muted));

        var forms = new List<(TextField, CheckOption, NetworkPlace)>();
        if (_window.CurrentPlaces is not { } m) _current.Controls.Add(new TextLabel(T("Sprawdzam…", "Checking…"), 13, 0, Muted));
        else if (m.Count == 0) _current.Controls.Add(new TextLabel(T("Komputer nie jest podłączony do żadnej sieci z routerem.", "The computer is not connected to any network with a router."), 13, 0, Muted));
        else foreach (NetworkPlace x in m) _current.Controls.Add(BuildForm(x, forms));
        _forms = [.. forms];
        LayoutPanel.Relayout(_savedList);
        LayoutPanel.Relayout(_current);
    }

    private Control BuildForm(NetworkPlace m, List<(TextField, CheckOption, NetworkPlace)> forms)
    {
        string where = T($"{(m.Wifi.Length > 0 ? $"Wi-Fi „{m.Wifi}”" : $"Karta „{m.Adapter}”")}, router {m.Gateway}", $"{(m.Wifi.Length > 0 ? $"Wi-Fi “{m.Wifi}”" : $"Adapter “{m.Adapter}”")}, router {m.Gateway}");
        if (_window.Trusted.FirstOrDefault(s => s.Matches(m)) is { } known) return new TextLabel(T($"{where}: to zapamiętana sieć „{known.Name}”.", $"{where}: this is the saved network “{known.Name}”."), 14);
        if (!m.CanRemember) return new TextLabel($"{where}: {(m.Mac.Length == 0 ? T("router nie odpowiada, więc nie da się jej zapamiętać.", "the router is not responding, so this network cannot be saved.") : T("takiego łącza nie da się zapamiętać.", "this kind of connection cannot be saved."))}", 14);
        var name = new TextField(m.Wifi, placeholder: T("Nazwa, na przykład Firma", "Name, for example Office"));
        name.Inner.MaxLength = 32;
        name.Inner.AccessibleName = T("Nazwa sieci", "Network name");
        var wifi = new CheckOption(T($"Poznawaj ją też po samej nazwie Wi-Fi „{m.Wifi}”", $"Also recognise it by the Wi-Fi name “{m.Wifi}” alone"), false);
        forms.Add((name, wifi, m));
        var adapter = new StackLayout(new TextLabel($"{where}, MAC {m.Mac}", 14), name) { Gap = 7 };
        if (m.Wifi.Length > 0) adapter.Controls.Add(wifi);
        adapter.Controls.Add(new RowLayout(new ActionButton(T("Zapamiętaj tę sieć", "Save this network"), () => BeginInvoke(() => AddNetwork(m, name.Value.Trim(), wifi.Checked)))));
        return adapter;
    }

    private void AddNetwork(NetworkPlace m, string name, bool byWifi)
    {
        if (name.Length == 0 || _window.Trusted.Any(s => s.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)))
        {
            QuestionDialog.ShowWarning(this, name.Length == 0 ? T("Wpisz nazwę sieci, na przykład „Firma”.", "Enter a network name, for example “Office”.") : T($"Sieć „{name}” już jest. Wpisz inną nazwę.", $"The network “{name}” already exists. Enter another name."));
            return;
        }
        if (_window.Remember(m, name, byWifi) is not { } s) return;
        if (Tunnel != null) _selected.Add(s.Id);
        RefreshState();
    }

    private static void DisposeChildren(Control c) { foreach (Control d in c.Controls.Cast<Control>().ToArray()) d.Dispose(); }
}
