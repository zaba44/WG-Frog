// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace FrogVXLAN;

/// <summary>Rachunki na sieciach IP, wspolne dla IPv4 i IPv6.</summary>
public static class Sieci
{
    public static int Pelny(IPAddress a) => a.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;

    public static IPNetwork Host(IPAddress a) => new(a, Pelny(a));

    /// <summary>Siec z dowolnego adresu: bity hosta sa zerowane.</summary>
    public static IPNetwork Utworz(IPAddress a, int prefiks)
    {
        byte[] b = a.GetAddressBytes();
        for (int i = 0; i < b.Length; i++)
        {
            int zostaje = Math.Clamp(prefiks - i * 8, 0, 8);
            b[i] &= (byte)(0xFF00 >> zostaje);
        }
        return new IPNetwork(new IPAddress(b), prefiks);
    }

    public static bool Zawiera(this IPNetwork duza, IPNetwork mala) =>
        duza.BaseAddress.AddressFamily == mala.BaseAddress.AddressFamily && duza.PrefixLength <= mala.PrefixLength && duza.Contains(mala.BaseAddress);

    public static bool Nachodzi(IPNetwork a, IPNetwork b) => a.Zawiera(b) || b.Zawiera(a);

    /// <summary>0.0.0.0/0 albo jego polowki, ktorymi czesto zastepuje sie trase domyslna.</summary>
    public static bool Domyslna(IPNetwork s) => s.PrefixLength <= 1;

    public static bool PojedynczyHost(IPNetwork s) => s.PrefixLength == Pelny(s.BaseAddress);

    /// <summary>Pierwszy adres hosta, zwykle router.</summary>
    public static IPAddress Pierwszy(IPNetwork s)
    {
        if (PojedynczyHost(s)) return s.BaseAddress;
        byte[] b = s.BaseAddress.GetAddressBytes();
        b[^1]++;
        return new IPAddress(b);
    }
}
