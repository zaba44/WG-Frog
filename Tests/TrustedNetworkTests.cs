// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net.NetworkInformation;
using System.Text.Json;
using FrogVXLAN.Processes;
using FrogVXLAN.Networking;
using FrogVXLAN.Service;
using Xunit;

namespace FrogVXLAN.Tests;

public sealed class TrustedNetworkTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("wgfrog").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    private static readonly TrustedNetwork Office = new() { Id = new Guid(9, 0, 0, new byte[8]), Name = "Firma", Mac = "AA:BB:CC:00:00:01", Gateway = "192.168.1.1", Wifi = "BIURO" };
    private static readonly NetworkPlace AtOffice = new("Ethernet", "192.168.1.1", "AA:BB:CC:00:00:01", ""), AtHotel = new("Wi-Fi", "192.168.1.1", "00:00:00:00:00:02", "Hotel");

    [Fact]
    public void Recognizes_a_network_by_mac_and_gateway_address()
    {
        Assert.True(Office.Matches(AtOffice));
        Assert.False(Office.Matches(AtHotel));   // same address, different router
        Assert.False(Office.Matches(AtOffice with { Gateway = "192.168.50.1" }));   // same router, guest network
        Assert.False(Office.Matches(AtHotel with { Wifi = "BIURO" }));   // name only with consent
        var byWifi = new TrustedNetwork { Mac = Office.Mac, Gateway = Office.Gateway, Wifi = "BIURO", MatchByWifiName = true };
        Assert.True(byWifi.Matches(AtHotel with { Wifi = "BIURO" }));
        Assert.False(new TrustedNetwork { MatchByWifiName = true }.Matches(new NetworkPlace("x", "", "", "")));   // empty against empty
    }

    [Fact]
    public void Tunnel_adapters_do_not_count()
    {
        Assert.True(NetworkSurroundings.IsCandidateAdapter(NetworkInterfaceType.Ethernet, "Ethernet", "Intel(R) Ethernet"));
        Assert.True(NetworkSurroundings.IsCandidateAdapter(NetworkInterfaceType.Wireless80211, "Wi-Fi", "Intel(R) Wi-Fi 6"));
        Assert.False(NetworkSurroundings.IsCandidateAdapter(NetworkInterfaceType.Ethernet, "FrogVXLAN", "TAP-Windows Adapter V9"));
        Assert.False(NetworkSurroundings.IsCandidateAdapter(NetworkInterfaceType.Ethernet, AdapterInstaller.AdapterName, "cokolwiek"));
        Assert.False(NetworkSurroundings.IsCandidateAdapter((NetworkInterfaceType)53, "Frog-dom", "WireGuard Tunnel"));
    }

    [Fact]
    public void Real_reading_returns_the_router_mac()
    {
        foreach (NetworkPlace m in NetworkSurroundings.Read(true).Where(m => m.CanRemember)) Assert.Matches("^([0-9A-F]{2}:)+[0-9A-F]{2}$", m.Mac);
    }

    [Fact]
    public void Sensor_announces_only_a_certain_change()
    {
        var c = new NetworkSensor();
        Assert.Null(c.Check([Office]).Trusted);
        c.Accept([AtOffice], 0);
        Assert.Null(c.Places);   // one reading is not enough
        c.Accept([AtOffice], 2000);
        Assert.Equal((true, "Firma"), c.Check([Office]));
        c.Accept([], 4000); c.Accept([AtOffice], 6000); c.Accept([AtOffice], 8000);   // a short break
        Assert.Equal(1, c.Version);
        NetworkPlace silent = AtHotel with { Mac = "" };
        for (int t = 10_000; t < 25_000; t += 2000) c.Accept([silent], t);
        Assert.True(c.Check([Office]).Trusted);   // the router is still silent, so no change
        c.Accept([silent], 25_000); c.Accept([silent], 27_000);
        Assert.Null(c.Check([Office]).Trusted);   // silent for good: unknown where we are
        c.Accept([silent, new("Modem", "0.0.0.0", NetworkPlace.NoMac, "")], 28_000); c.Accept([silent, new("Modem", "0.0.0.0", NetworkPlace.NoMac, "")], 29_000);
        Assert.False(c.Check([Office]).Trusted);
        c.Accept([], 30_000); c.Accept([], 32_000);
        Assert.Null(c.Check([Office]).Trusted);   // no network does not mean "outside the office"
        c.Accept([new("Ethernet", "fe80::1", "AA:BB:CC:00:00:09", "")], 34_000); c.Accept([new("Ethernet", "fe80::1", "AA:BB:CC:00:00:09", "")], 36_000);
        Assert.Null(c.Check([Office]).Trusted);   // IPv4 may arrive later
    }

    private static async Task<bool> WaitFor(Action tick, Func<bool> ready, int ms = 20_000)
    {
        for (long stop = Environment.TickCount64 + ms; !ready(); await Task.Delay(20))
        {
            if (Environment.TickCount64 > stop) return false;
            tick();
        }
        return true;
    }

    [Fact]
    public async Task Change_during_a_read_is_not_lost()
    {
        int reads = 0;
        using var input = new SemaphoreSlim(0);
        var c = new NetworkSensor { Read = _ => { reads++; input.Wait(); return []; } };
        c.Tick(false);
        Assert.True(SpinWait.SpinUntil(() => reads == 1, 20_000));
        c.NotifyChange();
        input.Release(2);
        Assert.True(await WaitFor(() => c.Tick(false), () => reads == 2, 1900));   // shorter than the usual interval between readings
    }

    [Fact]
    public void Manual_decision_lasts_until_the_network_changes()
    {
        var r = new NetworkRule();
        r.MarkManual();
        Assert.True(r.Update(true));
        Assert.True(r.IsManual);   // the first reading is not a network change
        Assert.False(r.Update(null));
        Assert.False(r.Update(true));
        Assert.True(r.Update(false));
        Assert.False(r.IsManual);
    }

    private static ServiceEntry Entry(params TrustedNetwork[] networks)
    {
        string k = Convert.ToBase64String(new byte[32]);
        return new() { Id = new Guid(1, 0, 0, new byte[8]), Name = "biuro", Networks = [.. networks], ConfigText = $"[Interface]\r\nPrivateKey = {k}\r\nAddress = 10.8.1.2/32\r\n[Peer]\r\nPublicKey = {k}\r\nAllowedIPs = 10.8.1.0/24\r\nEndpoint = 127.0.0.1:9\r\n" };
    }

    private ServiceCore CreateCore(List<string> connected) => new(_folder)
    {
        MakePlan = (p, _, _) => new WorkerRequest { Name = p.Name },
        ConnectTunnel = (t, z) => { connected.Add(t.Profile.Name); t.Phase = TunnelPhase.Running; return Task.CompletedTask; },
    };

    [Fact]
    public async Task Service_disconnects_in_a_trusted_network_and_connects_outside()
    {
        List<string> connected = [];
        ServiceCore p = CreateCore(connected);
        p.Sensor.Read = _ => throw new NetworkInformationException();   // the test itself says where it is
        async Task SwitchTo(NetworkPlace? m, int connections, TunnelPhase phase)
        {
            p.Sensor.Places = m == null ? [] : [m];
            bool exists = await WaitFor(p.Tick, () => connected.Count == connections && CurrentPhase() == phase);
            for (int i = 0; i < 3; i++) { p.Tick(); await Task.Delay(40); }   // and it should stay that way
            Assert.Equal((connections, phase, true), (connected.Count, CurrentPhase(), exists));
        }
        TunnelPhase CurrentPhase() => p.Execute(new ServiceCommand { Action = ServiceCommand.GetState }).Tunnels.Single().Phase is var f && f == TunnelPhase.WorkerUnresponsive ? TunnelPhase.Running : f;   // a fake tunnel sends no reports
        ServiceCommand Action(string what) => new() { Action = what, Id = Entry().Id, Request = new WorkerRequest() };

        p.Execute(new ServiceCommand { Action = ServiceCommand.Set, Entry = Entry(Office), Force = true });
        p.Tick(); Thread.Sleep(50);
        Assert.Empty(connected);   // it is not known yet where we are
        await SwitchTo(AtOffice, 0, TunnelPhase.Disconnected);
        await SwitchTo(AtHotel, 1, TunnelPhase.Running);
        await SwitchTo(null, 1, TunnelPhase.Running);   // no network changes nothing
        await SwitchTo(AtOffice, 1, TunnelPhase.Disconnected);

        p.Execute(Action(ServiceCommand.Connect));   // manually at the office
        await SwitchTo(AtOffice, 2, TunnelPhase.Running);
        await SwitchTo(AtHotel, 2, TunnelPhase.Running);
        await SwitchTo(AtOffice, 2, TunnelPhase.Disconnected);   // after returning, the rule is in charge again

        await SwitchTo(AtHotel, 3, TunnelPhase.Running);
        p.Execute(Action(ServiceCommand.Disconnect));   // manually outside the office
        p.OnNetworkChanged();
        await Task.Delay(2100);
        await SwitchTo(AtHotel, 3, TunnelPhase.Disconnected);

        ServiceCore n = CreateCore(connected);   // the service restarted in the same place
        n.Load();
        n.Sensor.Read = p.Sensor.Read;
        p = n;
        await SwitchTo(AtHotel, 3, TunnelPhase.Disconnected);
        await SwitchTo(AtOffice, 3, TunnelPhase.Disconnected);
        await SwitchTo(AtHotel, 4, TunnelPhase.Running);
    }

    [Fact]
    public async Task Tunnel_being_handed_over_waits_for_the_window()
    {
        List<string> connected = [];
        ServiceCore p = CreateCore(connected);
        p.Sensor.Read = _ => throw new NetworkInformationException();
        p.Sensor.Places = [AtHotel];
        p.Execute(new ServiceCommand { Action = ServiceCommand.Set, Entry = Entry(Office) });   // the window has not disconnected it on its side yet
        for (int i = 0; i < 5; i++) { p.Tick(); await Task.Delay(50); }
        Assert.Empty(connected);
        p.Sensor.Places = [AtOffice]; p.Tick();
        p.Sensor.Places = [AtHotel];
        Assert.True(await WaitFor(p.Tick, () => connected.Count == 1));
    }

    [Fact]
    public void Different_wifi_names_stay_different()
    {
        Assert.Equal("Żaba", NetworkSurroundings.Decode("Żaba"u8));
        Assert.NotEqual(NetworkSurroundings.Decode([0xFF, 0x41]), NetworkSurroundings.Decode([0xFE, 0x41]));
    }

    [Fact]
    public async Task Choosing_networks_takes_effect_at_once()
    {
        List<string> connected = [];
        ServiceCore p = CreateCore(connected);
        p.Sensor.Read = _ => throw new NetworkInformationException();
        p.Sensor.Places = [AtOffice];
        p.Execute(new ServiceCommand { Action = ServiceCommand.Set, Entry = Entry(), Force = true });
        Assert.True(await WaitFor(p.Tick, () => connected.Count == 1));
        p.Execute(new ServiceCommand { Action = ServiceCommand.Set, Entry = Entry(Office) });
        Assert.True(await WaitFor(p.Tick, () => p.Execute(new ServiceCommand { Action = ServiceCommand.GetState }).Tunnels.Single().Phase == TunnelPhase.Disconnected));
    }

    [Fact]
    public void Saved_state_and_hash_remember_networks()
    {
        var m = new TunnelStore { TrustedNetworks = [Office], Tunnels = [new TunnelProfile { Name = "a", DisconnectInNetworks = [Office.Id, Guid.NewGuid()], ConnectAtStart = true }] };
        TunnelStore n = JsonSerializer.Deserialize<TunnelStore>(JsonSerializer.Serialize(m))!;
        Assert.True(n.Tunnels[0].UsesTrustedNetworks);
        Assert.Equal("Firma", n.NetworksFor(n.Tunnels[0]).Single().Name);   // an unknown network simply drops out
        Assert.Equal(Entry(Office).ComputeHash(), Entry(Office).ComputeHash());
        Assert.NotEqual(Entry(Office).ComputeHash(), Entry().ComputeHash());
    }
}
