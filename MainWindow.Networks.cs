// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net.NetworkInformation;
using FrogVXLAN.Views;
using FrogVXLAN.Processes;
using FrogVXLAN.Networking;
using FrogVXLAN.Security;

namespace FrogVXLAN;

/// <summary>Trusted networks: selected tunnels are disconnected in them and connect on their own elsewhere. The service looks after its own tunnels.</summary>
partial class MainWindow : NetworksPage.INetworksHost
{
    private readonly NetworkSensor _sensor = new();
    private bool _applyingRules;
    private int _networksVersion;

    /// <summary>Tunnels from another computer: nothing connects on its own during this run.</summary>
    private bool _suppressAutoConnect;

    private void OnNetworkChanged(object? sender, EventArgs e) => _sensor.NotifyChange();

    /// <summary>Every second, from the window timer.</summary>
    private void WatchNetworks()
    {
        bool screen = _page is NetworksPage;
        if (!screen && !_tunnels.Any(t => t.Profile.UsesTrustedNetworks)) return;
        _sensor.Tick(screen || _store.TrustedNetworks.Any(s => s.MatchByWifiName));
        _ = ApplyRules();
    }

    private async Task ApplyRules()
    {
        if (_applyingRules || Vault is { IsOpen: false }) return;
        _applyingRules = true;
        try
        {
            bool newNetwork = _networksVersion != _sensor.Version;
            _networksVersion = _sensor.Version;
            var connect = new List<TunnelProcess>();
            foreach (TunnelProcess t in _tunnels.ToArray())
            {
                t.TrustedNow = "";
                if (!t.Profile.UsesTrustedNetworks) continue;
                var (trusted, name) = _sensor.Check(_store.NetworksFor(t.Profile));
                if (trusted == true) t.TrustedNow = name;
                if (t.Service != null) continue;
                bool changed = t.Rule.Update(trusted);
                if (t.Rule.IsManual || trusted == null) continue;
                if (trusted == true)
                {
                    _pendingRetries.Remove(t);
                    if (t.Phase is TunnelPhase.Disconnected or TunnelPhase.Disconnecting) continue;
                    Log(T($"[{t.Profile.Name}] Jesteśmy w zaufanej sieci „{name}”. Rozłączam.", $"[{t.Profile.Name}] This is the trusted network “{name}”. Disconnecting."));
                    _ = DisconnectAutomatically(t);
                }
                else if ((changed || newNetwork) && !t.IsActive && !_suppressAutoConnect) connect.Add(t);   // a new network is also a new chance after a collision with the previous one
            }
            if (connect.Count > 0) await ConnectAutomatically([.. connect]);
        }
        finally { _applyingRules = false; }
    }

    /// <summary>Right before an automatic connection: a few seconds may have passed since the decision and the computer may have changed networks.</summary>
    private bool NetworkAllows(TunnelProcess t) => !t.Profile.UsesTrustedNetworks || t.Service != null || t.Rule.IsManual || _sensor.Check(_store.NetworksFor(t.Profile)).Trusted == false;

    private async Task DisconnectAutomatically(TunnelProcess t)
    {
        Task work = t.Disconnect(false);
        RefreshState();
        await work;
        RefreshState();
    }

    // Trusted network pages

    IReadOnlyList<TrustedNetwork> NetworksPage.INetworksHost.Trusted => _store.TrustedNetworks;
    IReadOnlyList<NetworkPlace>? NetworksPage.INetworksHost.CurrentPlaces => _sensor.Places;
    string NetworksPage.INetworksHost.TunnelsUsing(TrustedNetwork s) => string.Join(", ", _tunnels.Where(t => t.Profile.DisconnectInNetworks.Contains(s.Id)).Select(t => t.Profile.Name));
    void NetworksPage.INetworksHost.ShowGeneral() => ShowSettings();
    void NetworksPage.INetworksHost.ShowSecurity() => ShowSecurity();
    void NetworksPage.INetworksHost.GoBack() => ShowHome();

    TrustedNetwork? NetworksPage.INetworksHost.Remember(NetworkPlace m, string name, bool byWifi)
    {
        if (!AllowChanges()) return null;
        var s = new TrustedNetwork { Name = name, Mac = m.Mac, Gateway = m.Gateway, Wifi = m.Wifi, MatchByWifiName = byWifi && m.Wifi.Length > 0 };
        _store.TrustedNetworks.Add(s);
        Save();
        Log(T($"Zapamiętano sieć „{name}”. {s.Description}.", $"Network “{name}” saved. {s.Description}."));
        return s;
    }

    bool NetworksPage.INetworksHost.Forget(TrustedNetwork s)
    {
        TunnelProcess[] affected = [.. _tunnels.Where(t => t.Profile.DisconnectInNetworks.Contains(s.Id))];
        if (!AllowChanges() || affected.Length > 0 && !AllowAutostart([.. affected.Select(t => t.Profile.Id)])) return false;
        if (!QuestionDialog.Confirm(this, T($"Zapomnieć sieć „{s.Name}”?", $"Forget the network “{s.Name}”?") + (affected.Length > 0 ? T($" Te tunele będą się w niej łączyć same: {string.Join(", ", affected.Select(t => t.Profile.Name))}.", $" These tunnels will connect automatically in it: {string.Join(", ", affected.Select(t => t.Profile.Name))}.") : ""), T("Zapomnij", "Forget"), true)) return false;
        _store.TrustedNetworks.Remove(s);
        foreach (TunnelProcess t in affected)
        {
            t.Profile.DisconnectInNetworks.Remove(s.Id);
            t.TrustedNow = "";
        }
        Save();
        return true;
    }

    public void ShowNetworks()
    {
        if (_page is NetworksPage { Tunnel: null }) return;
        if (Navigate(new NetworksPage(this))) NetworksOpened();
    }

    string IMainWindow.NetworkNames(TunnelProcess t) => string.Join(", ", _store.NetworksFor(t.Profile).Select(s => s.Name));

    public void EditNetworks(TunnelProcess t)
    {
        if (!AllowChanges()) return;
        if (Navigate(new NetworksPage(this, t.Profile.Name, t.Profile.DisconnectInNetworks, selected =>
        {
            if (selected.ToHashSet().SetEquals(t.Profile.DisconnectInNetworks)) { ShowHome(false); return; }
            // The rule connects and disconnects without asking, so it needs consent for both.
            if (!AllowChanges() || !AllowAutostart(t.Profile.Id) || MayBeRunning(t) && !AllowDisconnect(t)) return;
            t.Profile.DisconnectInNetworks = selected;
            t.Rule.Reset();
            _pendingRetries.Remove(t);
            t.TrustedNow = "";
            Save();
            ShowHome(false);
        }))) NetworksOpened();
    }

    private void NetworksOpened()
    {
        _sensor.NotifyChange();
        if (!_stopping) WatchNetworks();
    }
}
