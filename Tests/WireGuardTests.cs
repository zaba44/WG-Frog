// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Diagnostics;
using System.Net;
using FrogVXLAN.Processes;
using FrogVXLAN.Networking;
using FrogVXLAN.WireGuard;
using Xunit;

namespace FrogVXLAN.Tests;

public class WireGuardConfigTests
{
    private static readonly string K1 = Convert.ToBase64String([.. Enumerable.Range(1, 32).Select(i => (byte)i)]);
    private static readonly string K2 = Convert.ToBase64String([.. Enumerable.Range(50, 32).Select(i => (byte)i)]);

    private static string Sample(string interfaceText = "", string peer = "") => $"""
        # komentarz
        [Interface]
        PrivateKey = {K1}
        Address = 10.8.0.5/24, fd00::5/64
        DNS = 192.168.50.1, dom.lan
        {interfaceText}

        [Peer]
        PublicKey={K2}
        PresharedKey = {K1}
        AllowedIPs = 10.8.0.1/32, 192.168.50.7/24 # dom
        Endpoint = vpn.example:52551
        PersistentKeepalive = 25
        {peer}
        """;

    [Fact]
    public void Reads_a_typical_client_file()
    {
        WireGuardConfig k = WireGuardConfig.Parse("\uFEFF" + Sample("MTU = 1380\nListenPort = 1234").Replace("\n", "\r\n"));
        Assert.Equal(K1, Convert.ToBase64String(k.PrivateKey));
        Assert.Equal(["10.8.0.5/24", "fd00::5/64"], k.Addresses.Select(a => a.ToString()));
        Assert.Equal(["10.8.0.0/24", "fd00::/64"], k.Addresses.Select(a => a.Network.ToString()));
        Assert.Equal([IPAddress.Parse("192.168.50.1")], k.Dns);
        Assert.Equal(["dom.lan"], k.DnsDomains);
        Assert.Equal((1380, 1234), (k.Mtu, k.ListenPort));
        Peer w = Assert.Single(k.Peers);
        Assert.Equal(("vpn.example", 52551, 25), (w.Host, w.Port, w.Keepalive));
        Assert.Equal(["10.8.0.1/32", "192.168.50.0/24"], w.AllowedIPs.Select(a => a.ToString()));
        Assert.NotNull(w.PresharedKey);
    }

    [Fact]
    public void Reads_IPv6_server_address_and_never_runs_commands()
    {
        WireGuardConfig k = WireGuardConfig.Parse(Sample("PostUp = calc.exe\nTable = off").Replace("vpn.example:52551", "[2001:db8::1]:51820"));
        Assert.Equal(("2001:db8::1", 51820), (k.Peers[0].Host, k.Peers[0].Port));
        Assert.True(k.NoRoutes);
        Assert.Contains("PostUp", Assert.Single(k.Notes));
    }

    [Theory]
    [InlineData("MTU = abc", "MTU")]
    [InlineData("Addres = 1.2.3.4/24", "Addres")]
    [InlineData("Address = 1.2.3/24", "1.2.3/24")]
    [InlineData("Address = 1.2.3.4/33", "1.2.3.4/33")]
    [InlineData("bez znaku", "=")]
    public void Error_says_what_is_wrong(string line, string fragment) =>
        Assert.Contains(fragment, Assert.Throws<FormatException>(() => WireGuardConfig.Parse(Sample(line))).Message);

    [Fact]
    public void Bad_key_is_not_shown_in_the_message()
    {
        string m = Assert.Throws<FormatException>(() => WireGuardConfig.Parse(Sample().Replace(K1, "TajnyKlucz"))).Message;
        Assert.DoesNotContain("TajnyKlucz", m);
    }

    [Fact]
    public void Keys_are_masked_while_editing_and_return_on_save()
    {
        string text = Sample().ReplaceLineEndings("\r\n");
        string visible = KeyMasking.Mask(text, out List<string> keys);
        Assert.DoesNotContain(K1, visible);
        Assert.Contains(K2, visible);   // the public one may be shown
        WireGuardConfig k = WireGuardConfig.Parse(KeyMasking.Restore(visible, keys));
        Assert.Equal(K1, Convert.ToBase64String(k.PrivateKey));
        Assert.Equal(K1, Convert.ToBase64String(k.Peers[0].PresharedKey!));
    }

    [Fact]
    public void Key_on_disk_is_encrypted()
    {
        var p = new TunnelProfile { Name = "x", ConfigText = Sample() };
        Assert.DoesNotContain(K1, System.Text.Json.JsonSerializer.Serialize(p));
        Assert.Equal(Sample(), p.ConfigText);
    }

    [Fact]
    public void With_VXLAN_only_the_router_address_is_routed_by_default()
    {
        WireGuardConfig k = WireGuardConfig.Parse(Sample());
        Assert.Equal("10.8.0.1", TunnelProfile.GuessVtep(k));
        var p = new TunnelProfile { Name = "dom", ConfigText = Sample(), Vxlan = new() { Vtep = "10.8.0.1" } };
        Assert.Equal(["10.8.0.1/32"], p.RoutesFor(k).Select(t => t.ToString()));
        p.RouteOnlyVtep = false;
        Assert.Equal(2, p.RoutesFor(k).Count);
        Assert.Null(TunnelProfile.Validate("dom", Sample(), p.Vxlan));
        Assert.Contains("AllowedIPs", TunnelProfile.Validate("dom", Sample(), new() { Vtep = "10.0.0.1" }));
        Assert.Contains("tego komputera", TunnelProfile.Validate("dom", Sample().Replace("10.8.0.1/32", "10.8.0.0/24"), new() { Vtep = "10.8.0.5" }));
        Assert.NotNull(TunnelProfile.Validate("a/b", Sample(), null));
    }
}

public class RouteCollisionTests
{
    private static IPNetwork S(string s) => IPNetwork.Parse(s);

    // The layout comes from a real computer: three tunnels of the WireGuard app and a home network.
    private static readonly List<OccupiedNetwork> Occupied = RouteCollisions.Select(
    [
        new(S("192.168.1.0/24"), "biuro-wg", NetworkOwner.WireGuardApp), new(S("192.168.1.255/32"), "biuro-wg", NetworkOwner.WireGuardApp),
        new(S("10.30.1.10/32"), "biuro-wg", NetworkOwner.WireGuardApp),
        new(S("10.40.5.2/32"), "serwer", NetworkOwner.WireGuardApp), new(S("10.40.5.0/24"), "serwer", NetworkOwner.WireGuardApp),
        new(S("10.0.0.0/16"), "serwer", NetworkOwner.WireGuardApp),
        new(S("0.0.0.0/0"), "Ethernet", NetworkOwner.LocalNetwork), new(S("192.168.50.0/24"), "Ethernet", NetworkOwner.LocalNetwork),
        new(S("224.0.0.0/4"), "Ethernet", NetworkOwner.LocalNetwork), new(S("169.254.0.0/16"), "Ethernet", NetworkOwner.LocalNetwork),
        new(S("ff00::/8"), "Ethernet", NetworkOwner.LocalNetwork), new(S("fe80::/64"), "Ethernet", NetworkOwner.LocalNetwork),
    ]);

    [Fact]
    public void Consent_for_a_whole_network_covers_only_that_situation()
    {
        IPNetwork n = S("192.168.1.0/24");
        var adapter = new RouteCollision(n, new(n, "Ethernet", NetworkOwner.LocalNetwork));
        var tunnel = new RouteCollision(n, new(n, "Frog-inny", NetworkOwner.Frog));
        var other = new RouteCollision(S("10.0.0.0/8"), new(S("10.1.0.0/16"), "Ethernet", NetworkOwner.LocalNetwork));
        HashSet<IPAddress> router = [IPAddress.Parse("192.168.50.1")], foreign = [IPAddress.Parse("192.168.1.1")];
        string[] consent = [adapter.ConsentKey(router)!];
        Assert.Null(tunnel.ConsentKey(router));
        var (fresh, accepted) = RouteCollisions.Split([adapter, tunnel, other], consent, router);
        Assert.Equal([tunnel, other], fresh);
        Assert.Equal([adapter], accepted);
        Assert.Equal([adapter], RouteCollisions.Split([adapter], consent, foreign).New);   // a laptop in a foreign 192.168.1.x network with the router inside it
        Assert.Empty(RouteCollisions.Split([adapter], [adapter.ConsentKey(foreign)!], foreign).New);
    }

    private static string[] Texts(params string[] fresh) => [.. RouteCollisions.Find(fresh.Select(S), Occupied).Select(k => $"{k.New}<>{k.Occupied.Adapter}:{k.Occupied.Network}")];

    [Fact]
    public void Technical_entries_do_not_count_as_occupied() =>
        Assert.Equal(["192.168.1.0/24", "10.30.1.10/32", "10.40.5.0/24", "10.0.0.0/16", "0.0.0.0/0", "192.168.50.0/24"], Occupied.Select(z => z.Network.ToString()));

    [Fact]
    public void Finds_equal_narrower_and_wider()
    {
        Assert.Equal(["192.168.1.0/24<>biuro-wg:192.168.1.0/24"], Texts("192.168.1.0/24"));
        Assert.Equal(["10.0.5.0/24<>serwer:10.0.0.0/16"], Texts("10.0.5.0/24"));
        Assert.Equal(["192.168.0.0/16<>biuro-wg:192.168.1.0/24", "192.168.0.0/16<>Ethernet:192.168.50.0/24"], Texts("192.168.0.0/16"));
        Assert.Empty(Texts("10.1.0.0/16", "192.168.2.0/24", "fd00::/64"));
    }

    [Fact]
    public void Full_tunnel_collides_only_with_another_full_tunnel()
    {
        Assert.Empty(Texts("0.0.0.0/0"));
        Assert.Empty(Texts("0.0.0.0/1", "128.0.0.0/1"));
        Assert.Single(RouteCollisions.Find([S("0.0.0.0/0")], [new(S("0.0.0.0/0"), "Frog-x", NetworkOwner.Frog)]));
    }

    [Fact]
    public void Local_network_cannot_be_disconnected()
    {
        Assert.False(RouteCollisions.Find([S("192.168.50.0/24")], Occupied)[0].CanDisconnect);
        Assert.True(RouteCollisions.Find([S("192.168.1.0/24")], Occupied)[0].CanDisconnect);
    }

    [Fact]
    public void Narrowing_keeps_the_rest_and_adds_hosts()
    {
        IPNetwork[] routes = [S("192.168.1.0/24"), S("10.9.0.0/24")];
        Assert.Equal(["10.9.0.0/24", "192.168.1.10/32"], RouteCollisions.Narrow(routes, [S("192.168.1.0/24")], [IPAddress.Parse("192.168.1.10")]).Select(t => t.ToString()));
        Assert.Throws<FormatException>(() => RouteCollisions.Narrow(routes, [S("192.168.1.0/24")], [IPAddress.Parse("8.8.8.8")]));
    }

    [Fact]
    public void Suggestion_takes_DNS_or_router_and_skips_my_own_router()
    {
        IPNetwork[] bad = [S("192.168.1.0/24")];
        HashSet<IPAddress> none = [], mine = [IPAddress.Parse("192.168.1.1")];
        Assert.Equal(["192.168.1.5"], RouteCollisions.Suggest(bad, [IPAddress.Parse("192.168.1.5")], none, []).Select(a => a.ToString()));
        Assert.Equal(["192.168.1.1"], RouteCollisions.Suggest(bad, [], none, []).Select(a => a.ToString()));
        Assert.Empty(RouteCollisions.Suggest(bad, [], mine, []));
        Assert.Empty(RouteCollisions.Suggest(bad, [], none, [new(S("192.168.1.1/32"), "x", NetworkOwner.Frog)]));
    }

    [Fact]
    public void Reading_from_Windows_sees_the_local_network()
    {
        List<OccupiedNetwork> z = RouteCollisions.Occupied();
        Assert.Contains(z, s => s.Owner == NetworkOwner.LocalNetwork && !IpNetworks.IsDefaultRoute(s.Network));
        Assert.NotEmpty(RouteCollisions.ProtectedAddresses());
    }

    [Theory]
    [InlineData("10.1.2.3", 8, "10.0.0.0/8")]
    [InlineData("10.1.2.3", 0, "0.0.0.0/0")]
    [InlineData("10.1.2.255", 25, "10.1.2.128/25")]
    [InlineData("2001:db8::ff", 121, "2001:db8::80/121")]
    public void Mask_clears_host_bits(string a, int p, string result) => Assert.Equal(result, IpNetworks.Create(IPAddress.Parse(a), p).ToString());
}

public class MikroTikTests
{
    [Fact]
    public void Commands_have_an_undo_for_every_change()
    {
        var (d, c) = MikroTik.Commands("Dom żaba", "10.8.0.5", new VxlanSettings { Vtep = "10.8.0.1", Vni = 46 }, "bridge", "wireguard1");
        Assert.Contains("/interface vxlan add name=vxlan-dom-zaba vni=46 port=4789", d);
        Assert.Contains("remote-ip=10.8.0.5 port=4789", d);
        Assert.Contains("bridge=\"bridge\"", d);
        Assert.Contains("in-interface=\"wireguard1\"", d);
        Assert.Equal(4, d.Trim().Split('\n').Length);
        foreach (string s in new[] { "firewall filter", "bridge port", "vxlan vteps", "vxlan remove" }) Assert.Contains(s, c);
    }

    [Fact]
    public void Own_port_is_used_in_every_command_that_needs_it()
    {
        string d = MikroTik.Commands("x", "10.8.0.5", new VxlanSettings { Vtep = "10.8.0.1", Port = 5000 }, "bridge", "").Add;
        Assert.Contains("vni=46 port=5000", d);
        Assert.Contains("remote-ip=10.8.0.5 port=5000", d);
        Assert.Contains("dst-port=5000", d);
    }

    [Fact]
    public void Name_cannot_smuggle_a_command()
    {
        string d = MikroTik.Commands("x", "1.2.3.4", new VxlanSettings { Vtep = "1.2.3.1" }, "a\" [/system reboot] $x\n", "").Add;
        Assert.Contains("bridge=\"a\\\" \\[/system reboot] \\$x\"", d);
    }
}

public class ProcessKillerTests
{
    [Fact]
    public void Kills_a_process_and_accepts_a_missing_one()
    {
        using Process p = Process.Start(new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1") { CreateNoWindow = true })!;
        Assert.True(ProcessKiller.Kill(p.Id, 5000));
        Assert.True(p.HasExited);
        Assert.True(ProcessKiller.Kill(p.Id, 1000));
    }
}

public class PeerAddressTests
{
    private static readonly IPEndPoint Address = new(IPAddress.Parse("203.0.113.7"), 51820);

    private static Peer Server(string host, params string[] allowedIPs)
    {
        var p = new Peer { Host = host, Port = 51820 };
        p.AllowedIPs.AddRange(allowedIPs.Select(IPNetwork.Parse));
        return p;
    }

    /// <summary>Only names starting with "ok" exist.</summary>
    private static IPEndPoint?[] Resolve(IReadOnlyList<Peer> peers, List<string>? asked = null, params string[] routes) =>
        WireGuardTunnel.ResolveAddresses(peers, w => WireGuardTunnel.TakesOverInternet(peers, w, [.. routes.Select(IPNetwork.Parse)]), w =>
        {
            if (asked != null) lock (asked) asked.Add(w.Host);
            return w.Host.StartsWith("ok") ? Address : throw new InvalidOperationException(w.Host);
        }, 0);

    [Fact]
    public void Connects_to_the_servers_whose_names_are_known()
    {
        Assert.Equal([null, Address, null], Resolve([Server("office"), Server("ok"), Server("")]));
    }

    [Fact]
    public void A_slow_name_does_not_hold_up_the_known_servers()
    {
        using var end = new ManualResetEventSlim();
        IPEndPoint Ask(Peer w)
        {
            if (w.Host == "slow") end.Wait(20_000);
            return Address;
        }
        var time = Stopwatch.StartNew();
        Assert.Equal([null, Address], WireGuardTunnel.ResolveAddresses([Server("slow"), Server("ok")], w => false, Ask, 0, 50));
        Assert.True(time.ElapsedMilliseconds < 10_000);

        // The same name is worth waiting for when the tunnel cannot start without it.
        new Thread(() => { Thread.Sleep(300); end.Set(); }) { IsBackground = true }.Start();
        Assert.Equal([Address, Address], WireGuardTunnel.ResolveAddresses([Server("slow"), Server("ok")], w => w.Host == "slow", Ask, 0, 50));
    }

    [Fact]
    public void No_known_server_is_an_error_after_five_tries()
    {
        var asked = new List<string>();
        Assert.Equal("office", Assert.Throws<InvalidOperationException>(() => Resolve([Server("office")], asked)).Message);
        Assert.Equal(5, asked.Count);
        Assert.Throws<InvalidOperationException>(() => Resolve([Server("office"), Server("")]));   // the one without an Endpoint connects by itself, so it is not a server
    }

    [Theory]
    [InlineData("0.0.0.0/0")]
    [InlineData("128.0.0.0/1")]
    [InlineData("0.0.0.0/5", "8.0.0.0/7", "11.0.0.0/8", "12.0.0.0/6", "16.0.0.0/4", "32.0.0.0/3")]   // "everything except private networks"
    [InlineData("::/0")]
    [InlineData("2000::/4", "3000::/4")]
    public void An_unknown_server_for_the_whole_internet_stops_connecting(params string[] networks)
    {
        Peer[] peers = [Server("other"), Server("ok", "10.8.0.0/24"), Server("exit", networks)];
        Assert.Equal("exit", Assert.Throws<InvalidOperationException>(() => Resolve(peers, null, networks)).Message);
        Assert.NotNull(Resolve(peers, null, "10.8.0.1/32")[1]);   // without those routes the internet stays outside the tunnel
    }

    [Fact]
    public void The_internet_through_a_known_server_does_not_need_the_others() =>
        Assert.NotNull(Resolve([Server("office", "10.0.0.0/8", "fc00::/7"), Server("ok", "0.0.0.0/0", "::/0")], null, "0.0.0.0/0", "::/0", "10.0.0.0/8", "fc00::/7")[1]);

    [Fact]
    public void Narrower_networks_of_the_others_do_not_count()
    {
        Assert.NotNull(Resolve([Server("office", "32.0.0.0/3"), Server("ok", "32.0.0.0/4", "48.0.0.0/4")], null, "32.0.0.0/3", "32.0.0.0/4", "48.0.0.0/4")[1]);
        Assert.NotNull(Resolve([Server("office", "16.0.0.0/4", "16.0.0.0/5", "24.0.0.0/5"), Server("ok")], null, "16.0.0.0/4", "16.0.0.0/5", "24.0.0.0/5")[1]);   // its own overlapping networks count once
        Assert.Throws<InvalidOperationException>(() => Resolve([Server("office", "::/0", "0.0.0.0/0"), Server("ok", "10.0.0.5/32", "2001:db8::1/128")], null, "::/0", "0.0.0.0/0", "10.0.0.5/32"));
    }

    [Fact]
    public void WireGuard_chooses_the_narrowest_network()
    {
        Peer wide = Server("a", "0.0.0.0/0"), narrow = Server("b", "10.60.0.0/16"), same = Server("c", "10.60.0.0/16");
        Assert.Same(narrow, WireGuardTunnel.Owner([wide, narrow], IPNetwork.Parse("10.60.0.53/32")));
        Assert.Same(wide, WireGuardTunnel.Owner([wide, narrow], IPNetwork.Parse("10.0.0.0/8")));
        Assert.Same(same, WireGuardTunnel.Owner([narrow, same], IPNetwork.Parse("10.60.0.0/16")));   // the later peer takes the network over
        Assert.Null(WireGuardTunnel.Owner([narrow], IPNetwork.Parse("192.168.1.1/32")));
    }

    [Theory]
    [InlineData("10.60.0.53", 0, true)]
    [InlineData("10.60.0.53", 16, true)]
    [InlineData("10.60.0.53", 24, false)]   // the local network is narrower, so it keeps its DNS
    [InlineData("10.61.0.53", 0, false)]
    public void Notices_that_a_server_would_take_over_the_dns(string dns, int prefix, bool expected)
    {
        Peer office = Server("office", "10.60.0.0/16"), other = Server("ok", "10.61.0.0/16");
        IPNetwork[] routes = [.. office.AllowedIPs, .. other.AllowedIPs];
        Assert.Equal(expected, WireGuardTunnel.TakesOverDns([office, other], office, routes, [(IPAddress.Parse(dns), prefix)]));
        Assert.False(WireGuardTunnel.TakesOverDns([office, other], office, [.. other.AllowedIPs], [(IPAddress.Parse(dns), prefix)]));
    }

    [Fact]
    public async Task An_unknown_or_slow_name_does_not_hold_back_the_other_peers()
    {
        using var end = new ManualResetEventSlim();
        using var second = new ManualResetEventSlim();
        var used = new System.Collections.Concurrent.ConcurrentQueue<int>();
        int[] busy = new int[4];
        IPEndPoint Resolve(int i)
        {
            if (i == 0) throw new InvalidOperationException("no such name");
            if (i == 1) end.Wait(20_000);
            return Address;
        }
        void Use(int i, IPEndPoint fresh)
        {
            if (i == 2) throw new InvalidOperationException("the adapter refused");
            used.Enqueue(i);
            if (i == 3) second.Set();
        }
        Task all = WireGuardTunnel.RefreshAddresses([0, 1, 2, 3], busy, Resolve, Use);
        Assert.True(second.Wait(10_000));
        await WireGuardTunnel.RefreshAddresses([1], busy, Resolve, Use);   // the previous query is still running, so there is no second one
        Assert.Equal([3], used);
        end.Set();
        await all;
        Assert.Equal([3, 1], used);
        Assert.Equal([0, 0, 0, 0], busy);
    }
}
