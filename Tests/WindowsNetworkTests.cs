// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using FrogVXLAN.Networking;
using Xunit;

namespace FrogVXLAN.Tests;

/// <summary>Reading only: confirms that Windows structures are read from the right offsets.</summary>
public class WindowsNetworkTests
{
    [Fact]
    public void MTU_from_Windows_matches_what_NET_reports()
    {
        int checkedCount = 0;
        foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            if (!ni.Supports(NetworkInterfaceComponent.IPv4)) continue;
            IPv4InterfaceProperties v4 = ni.GetIPProperties().GetIPv4Properties();
            IpParameters? p = WindowsNetwork.ReadParameters(v4.Index, AddressFamily.InterNetwork);
            Assert.NotNull(p);
            Assert.Equal(v4.Mtu, p.Mtu);
            Assert.InRange(p.Metric, 0, 9999);
            checkedCount++;
        }
        Assert.True(checkedCount > 0);
    }

    [Fact]
    public void Internet_route_points_to_an_existing_interface_and_its_address()
    {
        NetworkRoute? t = WindowsNetwork.FindRoute(IPAddress.Parse("1.1.1.1"));
        Assert.NotNull(t);
        NetworkInterface? ni = WindowsNetwork.FindInterface(t.Path.InterfaceIndex);
        Assert.NotNull(ni);
        Assert.Contains(ni.GetIPProperties().UnicastAddresses, a => a.Address.Equals(t.Path.LocalAddress));
    }

    [Theory]
    [InlineData("192.168.50.55", "192.168.50.1", 24, true)]
    [InlineData("192.168.50.55", "192.168.145.1", 24, false)]
    [InlineData("10.0.0.1", "10.0.0.2", 32, false)]
    public void Same_network(string a, string b, int prefix, bool result) =>
        Assert.Equal(result, VxlanConnection.IsSameNetwork(IPAddress.Parse(a), IPAddress.Parse(b), prefix));

    [Theory]
    [InlineData(7, 7, true)]
    [InlineData(3, 7, false)]   // a route through a regular adapter or another tunnel
    [InlineData(3, null, true)]   // VXLAN alone, chosen deliberately
    public void VXLAN_goes_only_through_its_own_WireGuard(int adapter, int? wireGuard, bool allowed)
    {
        Assert.Equal(allowed, VxlanConnection.IsOnPath(new NetworkRoute(new NetworkPath(IPAddress.Loopback, adapter), "x", "WireGuard Tunnel", 1420), wireGuard));
        Assert.Equal(wireGuard == null, VxlanConnection.IsOnPath(null, wireGuard));
    }

    [Theory]
    [InlineData("10.8.0.1", true)]
    [InlineData("172", false)]
    [InlineData("::1", false)]
    [InlineData("router", false)]
    public void Vtep_address_in_settings(string vtep, bool good) =>
        Assert.Equal(good, new VxlanSettings { Vtep = vtep }.Validate() == null);

    [Theory]
    [InlineData(@"v2.33|Action=Block|Active=TRUE|Dir=In|Protocol=17|Profile=Private|App=C:\x\frogvxlan.exe|Name=frogvxlan.exe|", true)]
    [InlineData(@"v2.33|Action=Block|Active=TRUE|Dir=In|Protocol=6|App=C:\x\frogvxlan.exe|", false)]
    [InlineData(@"v2.33|Action=Block|Active=FALSE|Dir=In|Protocol=17|App=C:\x\frogvxlan.exe|", false)]
    [InlineData(@"v2.33|Action=Allow|Active=TRUE|Dir=In|Protocol=17|App=C:\x\frogvxlan.exe|", false)]
    [InlineData(@"v2.33|Action=Block|Active=TRUE|Dir=In|Protocol=17|App=C:\y\frogvxlan.exe|", false)]
    public void Recognizes_a_firewall_block(string rule, bool result) => Assert.Equal(result, WindowsNetwork.IsBlockRule(rule, @"C:\X\FrogVXLAN.exe"));

    [Theory]
    [InlineData(0, true, 1, 17, @"C:\x\frogvxlan.exe", true)]
    [InlineData(0, true, 1, 256, @"C:\x\frogvxlan.exe", true)]
    [InlineData(0, true, 1, 6, @"C:\x\frogvxlan.exe", false)]   // TCP
    [InlineData(1, true, 1, 17, @"C:\x\frogvxlan.exe", false)]   // allow rule
    [InlineData(0, false, 1, 17, @"C:\x\frogvxlan.exe", false)]   // disabled
    [InlineData(0, true, 2, 17, @"C:\x\frogvxlan.exe", false)]   // outbound
    [InlineData(0, true, 1, 17, @"C:\y\frogvxlan.exe", false)]
    [InlineData(0, true, 1, 17, null, false)]   // a block for all programs
    public void Removes_only_the_block_of_this_program(int action, bool enabled, int direction, int protocol, string? file, bool result) =>
        Assert.Equal(result, WindowsNetwork.IsBlockRule(action, enabled, direction, protocol, file, @"C:\X\FrogVXLAN.exe"));
}
