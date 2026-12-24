// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace FrogVXLAN;

/// <summary>IP network arithmetic shared by IPv4 and IPv6.</summary>
public static class IpNetworks
{
    public static int HostPrefixLength(IPAddress a) => a.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;

    public static IPNetwork Host(IPAddress a) => new(a, HostPrefixLength(a));

    /// <summary>A network from any address: the host bits are cleared.</summary>
    public static IPNetwork Create(IPAddress a, int prefix)
    {
        byte[] b = a.GetAddressBytes();
        for (int i = 0; i < b.Length; i++)
        {
            int remaining = Math.Clamp(prefix - i * 8, 0, 8);
            b[i] &= (byte)(0xFF00 >> remaining);
        }
        return new IPNetwork(new IPAddress(b), prefix);
    }

    public static bool ContainsNetwork(this IPNetwork larger, IPNetwork smaller) =>
        larger.BaseAddress.AddressFamily == smaller.BaseAddress.AddressFamily && larger.PrefixLength <= smaller.PrefixLength && larger.Contains(smaller.BaseAddress);

    public static bool Overlap(IPNetwork a, IPNetwork b) => a.ContainsNetwork(b) || b.ContainsNetwork(a);

    /// <summary>0.0.0.0/0 or its halves, which are often used in place of the default route.</summary>
    public static bool IsDefaultRoute(IPNetwork s) => s.PrefixLength <= 1;

    public static bool IsSingleHost(IPNetwork s) => s.PrefixLength == HostPrefixLength(s.BaseAddress);

    /// <summary>The first host address, usually the router.</summary>
    public static IPAddress FirstHost(IPNetwork s)
    {
        if (IsSingleHost(s)) return s.BaseAddress;
        byte[] b = s.BaseAddress.GetAddressBytes();
        b[^1]++;
        return new IPAddress(b);
    }
}
