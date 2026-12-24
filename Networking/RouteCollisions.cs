// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace FrogVXLAN.Networking;

public enum NetworkOwner { Frog, WireGuardApp, OtherTunnel, LocalNetwork }

/// <summary>A network Windows already routes to some adapter.</summary>
public sealed record OccupiedNetwork(IPNetwork Network, string Adapter, NetworkOwner Owner);

public sealed record RouteCollision(IPNetwork New, OccupiedNetwork Occupied)
{
    public bool CanDisconnect => Occupied.Owner is NetworkOwner.Frog or NetworkOwner.WireGuardApp;

    private string Where => Occupied.Owner switch
    {
        NetworkOwner.Frog => T($"tunel „{RouteCollisions.WithoutPrefix(Occupied.Adapter)}”", $"the tunnel “{RouteCollisions.WithoutPrefix(Occupied.Adapter)}”"),
        NetworkOwner.WireGuardApp => T($"tunel „{Occupied.Adapter}” z aplikacji WireGuard", $"the WireGuard app tunnel “{Occupied.Adapter}”"),
        NetworkOwner.OtherTunnel => T($"połączenie „{Occupied.Adapter}”", $"the connection “{Occupied.Adapter}”"),
        _ => T($"sieć lokalna na karcie „{Occupied.Adapter}”", $"the local network on “{Occupied.Adapter}”"),
    };

    public bool WithLocalNetwork => Occupied.Owner == NetworkOwner.LocalNetwork;

    public string Description =>
        New == Occupied.Network && WithLocalNetwork ? T($"{New}: tę samą sieć ma też karta „{Occupied.Adapter}”. Pierwszeństwo ma tunel.", $"{New}: the adapter “{Occupied.Adapter}” has the same network. The tunnel takes priority.")
        : New == Occupied.Network ? T($"{New}: tę samą sieć ma już {Where}. Nie wiadomo, którędy poszedłby ruch.", $"{New}: {Where} already has the same network. It is unclear which way the traffic would go.")
        : Occupied.Network.ContainsNetwork(New) ? T($"{New}: leży w sieci {Occupied.Network}, którą ma {Where}. Nowy tunel przejąłby tę część.", $"{New}: is part of {Occupied.Network}, which belongs to {Where}. The new tunnel would take over this part.")
        : T($"{New}: obejmuje sieć {Occupied.Network}, którą ma {Where}. Ta część zostałaby tam, reszta poszłaby nowym tunelem.", $"{New}: contains {Occupied.Network}, which belongs to {Where}. That part would stay there and the rest would use the new tunnel.");

    /// <summary>The same as plain information, when the user chose it.</summary>
    public string Notice =>
        New == Occupied.Network || Occupied.Network.ContainsNetwork(New) ? T($"{New} idzie przez tunel, choć jest też na karcie „{Occupied.Adapter}”.", $"{New} goes through the tunnel, although it is also on “{Occupied.Adapter}”.")
        : T($"{New} idzie przez tunel, a {Occupied.Network} zostaje na karcie „{Occupied.Adapter}”.", $"{New} goes through the tunnel, while {Occupied.Network} stays on “{Occupied.Adapter}”.");

    /// <summary>
    /// The key under which a tunnel remembers the consent "whole network through the tunnel". A network with this computer's router or DNS is
    /// a different situation (someone joined a foreign network with the same addresses), so it needs its own consent. Null = with another tunnel; that is not remembered.
    /// </summary>
    public string? ConsentKey(IReadOnlySet<IPAddress> gateways) => !WithLocalNetwork ? null : New + (gateways.Any(b => New.Contains(b)) ? "+router" : "");
}

/// <summary>Pure logic of overlapping networks and a list of what is occupied in Windows.</summary>
public static class RouteCollisions
{
    private const string Prefix = "Frog-";

    public static string WithoutPrefix(string adapter) => adapter.StartsWith(Prefix) ? adapter[Prefix.Length..] : adapter;

    public static List<RouteCollision> Find(IEnumerable<IPNetwork> fresh, IEnumerable<OccupiedNetwork> occupied)
    {
        var list = new List<RouteCollision>();
        OccupiedNetwork[] z = [.. occupied];
        foreach (IPNetwork n in fresh.Distinct())
            foreach (OccupiedNetwork s in z)
            {
                if (!IpNetworks.Overlap(n, s.Network)) continue;
                // A full tunnel always gives way to more specific networks, so it collides only with another full tunnel.
                if (IpNetworks.IsDefaultRoute(n) != IpNetworks.IsDefaultRoute(s.Network)) continue;
                if (IpNetworks.IsDefaultRoute(n) && s.Owner == NetworkOwner.LocalNetwork) continue;
                list.Add(new RouteCollision(n, s));
            }
        return list;
    }

    /// <summary>Networks from the routing table, without technical entries and without those contained in others on the same adapter.</summary>
    public static List<OccupiedNetwork> Occupied(params string[] skipAdapters)
    {
        var adapters = new Dictionary<int, (string Name, NetworkOwner Owner)>();
        HashSet<string> services = [.. WireGuardAppTunnels.Running()];
        foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || skipAdapters.Contains(ni.Name)) continue;
            bool wg = ni.Description.StartsWith("WireGuard", StringComparison.OrdinalIgnoreCase);
            NetworkOwner owner = wg && ni.Name.StartsWith(Prefix) ? NetworkOwner.Frog
                : wg && services.Contains(ni.Name) ? NetworkOwner.WireGuardApp
                : wg || ni.NetworkInterfaceType is NetworkInterfaceType.Ppp or NetworkInterfaceType.Tunnel
                    || ni.Description.Contains("Wintun", StringComparison.OrdinalIgnoreCase) || ni.Description.Contains("TAP-", StringComparison.OrdinalIgnoreCase)
                    ? NetworkOwner.OtherTunnel : NetworkOwner.LocalNetwork;
            foreach (int i in InterfaceIndexes(ni)) adapters[i] = (ni.Name, owner);
        }
        return Select(RouteTable.ReadAll().Where(t => adapters.ContainsKey(t.Interface)).Select(t => new OccupiedNetwork(t.Network, adapters[t.Interface].Name, adapters[t.Interface].Owner)));
    }

    public static List<OccupiedNetwork> Select(IEnumerable<OccupiedNetwork> routes) =>
        [.. routes.Where(t => !IsTechnical(t.Network)).GroupBy(t => t.Adapter).SelectMany(g =>
        {
            OccupiedNetwork[] s = [.. g.Distinct()];
            return s.Where(a => !s.Any(b => b != a && !IpNetworks.IsDefaultRoute(b.Network) && b.Network.ContainsNetwork(a.Network)));
        })];

    private static bool IsTechnical(IPNetwork s)
    {
        byte[] b = s.BaseAddress.GetAddressBytes();
        if (s.BaseAddress.AddressFamily == AddressFamily.InterNetwork)
            return b[0] is 127 || b[0] >= 224 || b[0] == 169 && b[1] == 254;
        return b[0] == 0xFF || b[0] == 0xFE && (b[1] & 0xC0) == 0x80 || IPAddress.IsLoopback(s.BaseAddress);
    }

    private static IEnumerable<int> InterfaceIndexes(NetworkInterface ni)
    {
        int v4 = WindowsNetwork.IPv4Index(ni), v6 = 0;
        try { v6 = ni.GetIPProperties().GetIPv6Properties()?.Index ?? 0; }
        catch (NetworkInformationException) { }
        return new[] { v4, v6 }.Where(i => i != 0).Distinct();
    }

    /// <summary>Collisions of a tunnel about to connect: of its routes, and of its address subnet when no route covers it.</summary>
    public static List<RouteCollision> FindForNew(List<IPNetwork> routes, IPNetwork[] addresses, List<OccupiedNetwork> occupied) =>
        Find([.. routes, .. addresses.Where(a => !routes.Any(x => !IpNetworks.IsDefaultRoute(x) && x.ContainsNetwork(a)))], occupied);

    public static List<IPAddress> ChosenBefore(TunnelProfile p, IPNetwork[] colliding, IReadOnlySet<IPAddress> protectedAddresses) =>
        [.. p.LastAddresses.Select(IPAddress.Parse).Where(a => colliding.Any(s => s.Contains(a)) && !protectedAddresses.Contains(a))];

    /// <summary>An error description for the /32 addresses that should go through the tunnel, or null.</summary>
    public static string? ValidateAddresses(IEnumerable<IPAddress> list, List<IPNetwork> routes, IReadOnlySet<IPAddress> protectedAddresses, List<OccupiedNetwork> occupied)
    {
        foreach (IPAddress a in list)
        {
            if (protectedAddresses.Contains(a)) return T($"{a} to adres tego komputera albo jego routera lub serwera DNS. Po skierowaniu go w tunel mógłby zniknąć internet.", $"{a} is the address of this computer, its router or its DNS server. Sending it into the tunnel could cut off the internet.");
            if (occupied.Find(s => IpNetworks.IsSingleHost(s.Network) && s.Network.BaseAddress.Equals(a)) is { } z) return T($"{a} jest już kierowany na kartę „{z.Adapter}”.", $"{a} is already routed to the adapter “{z.Adapter}”.");
            if (!routes.Any(s => s.Contains(a))) return T($"{a} nie należy do AllowedIPs tego tunelu.", $"{a} is not in this tunnel's AllowedIPs.");
        }
        return null;
    }

    /// <summary>Separates the overlaps the user has already agreed to.</summary>
    public static (List<RouteCollision> New, List<RouteCollision> Accepted) Split(IEnumerable<RouteCollision> collisions, IReadOnlyCollection<string> permissions, IReadOnlySet<IPAddress> gateways)
    {
        ILookup<bool, RouteCollision> l = collisions.ToLookup(k => k.ConsentKey(gateways) is { } key && permissions.Contains(key));
        return ([.. l[false]], [.. l[true]]);
    }

    /// <summary>Routers and DNS servers of regular adapters.</summary>
    public static HashSet<IPAddress> Gateways(params string[] skipAdapters) => Addresses(false, skipAdapters);

    /// <summary>Addresses that must not be routed into the tunnel: my own, and the gateways and DNS servers of regular adapters.</summary>
    public static HashSet<IPAddress> ProtectedAddresses(params string[] skipAdapters) => Addresses(true, skipAdapters);

    private static HashSet<IPAddress> Addresses(bool own, string[] skipAdapters)
    {
        var set = new HashSet<IPAddress>();
        foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || skipAdapters.Contains(ni.Name)) continue;
            IPInterfaceProperties w = ni.GetIPProperties();
            if (own) set.UnionWith(w.UnicastAddresses.Select(a => a.Address));
            set.UnionWith(w.GatewayAddresses.Select(a => a.Address));
            if (w.GatewayAddresses.Count > 0) set.UnionWith(w.DnsAddresses);
        }
        set.Remove(IPAddress.Any);
        set.Remove(IPAddress.IPv6Any);
        return set;
    }

    /// <summary>
    /// Replaces the colliding networks with single addresses. A more specific /32 route beats the whole network of the other tunnel,
    /// so both can work at the same time. An address outside AllowedIPs is an error, because WireGuard would not let it through anyway.
    /// </summary>
    public static List<IPNetwork> Narrow(IReadOnlyCollection<IPNetwork> routes, IEnumerable<IPNetwork> colliding, IEnumerable<IPAddress> hosts)
    {
        HashSet<IPNetwork> excluded = [.. colliding];
        List<IPNetwork> result = [.. routes.Where(t => !excluded.Contains(t))];
        foreach (IPAddress h in hosts)
        {
            if (!routes.Any(t => t.Contains(h))) throw new FormatException(T($"Adres {h} nie należy do AllowedIPs tego tunelu.", $"The address {h} is not in this tunnel's AllowedIPs."));
            result.Add(IpNetworks.Host(h));
        }
        return [.. result.Distinct()];
    }

    /// <summary>What to suggest: DNS servers and the router from the colliding networks, unless they are occupied.</summary>
    public static List<IPAddress> Suggest(IEnumerable<IPNetwork> colliding, IEnumerable<IPAddress> known, ISet<IPAddress> protectedAddresses, IEnumerable<OccupiedNetwork> occupied)
    {
        HashSet<IPAddress> hosts = [.. occupied.Where(z => IpNetworks.IsSingleHost(z.Network)).Select(z => z.Network.BaseAddress)];
        IPAddress[] knownList = [.. known];
        var result = new List<IPAddress>();
        foreach (IPNetwork s in colliding.Distinct().Where(s => !IpNetworks.IsDefaultRoute(s)))
        {
            IPAddress[] w = [.. knownList.Where(s.Contains)];
            result.AddRange((w.Length > 0 ? w : [IpNetworks.FirstHost(s)]).Where(a => !protectedAddresses.Contains(a) && !hosts.Contains(a)));
        }
        return [.. result.Distinct()];
    }
}
