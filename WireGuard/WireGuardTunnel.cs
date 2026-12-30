// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using FrogVXLAN.Networking;

namespace FrogVXLAN.WireGuard;

/// <summary>One running WireGuard tunnel: adapter, addresses, routes, DNS and watching the server address.</summary>
public sealed class WireGuardTunnel : IDisposable
{
    private const int WireGuardOverhead = 80;

    private readonly WireGuardConfig _cfg;
    private readonly Action<string> _log;
    private readonly WireGuardNt _adapter;
    private readonly IPEndPoint?[] _addresses;
    private readonly long _startedAt = Environment.TickCount64;
    private long _nextCheck;
    private readonly int[] _resolving;

    /// <summary>Servers without an address at the start, until their first handshake.</summary>
    private readonly List<Peer> _latecomers;
    private readonly IPAddress[] _dns;
    private readonly Guid _adapterId;
    private IPAddress[] _dnsInUse = [];
    private bool _dnsPending;
    private readonly List<Peer> _wokenPeers;
    private readonly PeerLiveness _liveness = new();

    public int Mtu { get; }
    public int Index { get; }
    public string PublicKey { get; }

    public static string AdapterName(string profile) => "Frog-" + profile;

    /// <summary>Constant for a profile, so that Windows does not create a new network on every connection.</summary>
    /// <param name="variant">A spare identifier for when Windows rejects the primary one.</param>
    public static Guid AdapterId(Guid profile, int variant = 0) => new(SHA256.HashData(Encoding.UTF8.GetBytes("FrogVXLAN/" + profile + (variant == 0 ? "" : "/" + variant)))[..16]);

    public const int IdVariants = 4;

    /// <summary>
    /// After a killed process Windows may hold remains of the adapter, and every next one with the same identifier fails with error 0x1F
    /// until the computer is restarted. With another identifier the adapter comes up at once.
    /// </summary>
    private static (WireGuardNt Adapter, Guid Id) CreateAdapter(string name, Guid profile, Action<string> log)
    {
        for (int w = 0; ; w++)
        {
            Guid id = AdapterId(profile, w);
            try { return (new WireGuardNt(AdapterName(name), id), id); }
            catch (InvalidOperationException e) when (w + 1 < IdVariants)
            {
                log(T($"{e.Message} Próbuję z nowym identyfikatorem karty.", $"{e.Message} Trying again with a new adapter identifier."));
            }
        }
    }

    /// <param name="routes">Networks routed into the tunnel. May be narrower than AllowedIPs when another tunnel occupies some of them.</param>
    /// <param name="addressesAsHosts">Tunnel addresses without their own subnet, because it collides with another one.</param>
    public WireGuardTunnel(string name, Guid profile, WireGuardConfig cfg, IReadOnlyCollection<IPNetwork> routes, bool useHostPrefixes, bool dns, Action<string> log)
    {
        _cfg = cfg;
        _log = log;
        foreach (string u in cfg.Notes) log(u);
        _resolving = new int[cfg.Peers.Count];
        var resolvers = new Lazy<List<(IPAddress, int)>>(SystemResolvers);
        _addresses = ResolveAddresses(cfg.Peers, w => TakesOverInternet(cfg.Peers, w, routes) || TakesOverDns(cfg.Peers, w, routes, resolvers.Value), ResolveAddress);
        _latecomers = [.. cfg.Peers.Where((w, i) => w.Host.Length > 0 && _addresses[i] == null)];
        foreach (Peer w in _latecomers)
            log(T($"UWAGA: nie udało się znaleźć adresu serwera {w.Host}. Łączę się z pozostałymi, a ten dołączę, gdy jego nazwa zacznie działać.", $"WARNING: could not find the address of the server {w.Host}. Connecting to the others; this one will join when its name starts working."));

        _wokenPeers = [.. cfg.Peers.Where(w => w.Keepalive == 0 && w.Host.Length > 0)];

        int version = WireGuardNt.RunningVersion();
        if (version != 0 && version != WireGuardNt.DriverVersion)
            log(T($"UWAGA: w Windows działa sterownik WireGuard {version >> 16}.{version & 0xFFFF}, a program ma 1.1. Przy podmianie inne tunele WireGuard mogą się na chwilę rozłączyć.", $"WARNING: Windows is running WireGuard driver {version >> 16}.{version & 0xFFFF}, while the program has 1.1. Other WireGuard tunnels may disconnect briefly when it is replaced."));

        Mtu = cfg.Mtu != 0 ? cfg.Mtu : Math.Clamp(PathMtu() - WireGuardOverhead, 1280, 1420);
        (_adapter, Guid id) = CreateAdapter(name, profile, log);
        try
        {
            _adapter.Configure(cfg, _addresses);
            _adapter.Enable();
            int index = Index = RouteTable.AdapterIndex(_adapter.Luid);
            bool default4 = routes.Any(t => t.PrefixLength == 0 && t.BaseAddress.AddressFamily == AddressFamily.InterNetwork);
            bool default6 = routes.Any(t => t.PrefixLength == 0 && t.BaseAddress.AddressFamily == AddressFamily.InterNetworkV6);
            WindowsNetwork.ApplyWireGuard(index, AddressFamily.InterNetwork, Mtu, default4);
            WindowsNetwork.ApplyWireGuard(index, AddressFamily.InterNetworkV6, Math.Max(1280, Mtu), default6);
            foreach (TunnelAddress a in cfg.Addresses)
                RouteTable.AddAddress(_adapter.Luid, a.Address, useHostPrefixes ? IpNetworks.HostPrefixLength(a.Address) : a.PrefixLength);
            foreach (IPNetwork t in routes) RouteTable.Add(_adapter.Luid, t);

            // A DNS server from a network that does not go through the tunnel would only slow down all queries.
            _dns = dns ? [.. cfg.Dns.Where(d => !cfg.Routes.Any(t => t.Contains(d)) || routes.Any(t => t.Contains(d)))] : [];
            _adapterId = id;
            UseDns();
            if (cfg.Dns.Count > _dns.Length) log(T("Serwery DNS z konfiguracji pominięte: ", "DNS servers from the configuration skipped: ") + string.Join(", ", cfg.Dns.Except(_dns)) + ".");
            PublicKey = _adapter.ReadPeers().PublicKey;
        }
        catch { _adapter.Dispose(); throw; }
        log(T($"WireGuard włączony: adres {string.Join(", ", cfg.Addresses.Select(a => a.Address))}, MTU {Mtu}, trasy: {(routes.Count == 0 ? "brak" : string.Join(", ", routes))}.", $"WireGuard is on: address {string.Join(", ", cfg.Addresses.Select(a => a.Address))}, MTU {Mtu}, routes: {(routes.Count == 0 ? "none" : string.Join(", ", routes))}."));
    }

    private int PathMtu()
    {
        foreach (IPEndPoint? e in _addresses)
            if (e is { AddressFamily: AddressFamily.InterNetwork } && WindowsNetwork.FindRoute(e.Address) is { Mtu: > 0 } t) return t.Mtu;
        return 1500;
    }

    private static IPEndPoint ResolveAddress(Peer w)
    {
        try
        {
            if (IPAddress.TryParse(w.Host, out IPAddress? known)) return new IPEndPoint(known, w.Port);
            IPAddress[] a = Dns.GetHostAddresses(w.Host);
            return new IPEndPoint(a.FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork) ?? a[0], w.Port);
        }
        catch (Exception e) when (e is SocketException or IndexOutOfRangeException)
        {
            throw new InvalidOperationException(T($"Nie udało się znaleźć adresu serwera {w.Host}. Sprawdź internet i DNS.", $"Could not find the address of the server {w.Host}. Check the internet connection and DNS."), e);
        }
    }

    /// <summary>
    /// Addresses of all servers, asked at the same time. A name that cannot be resolved gives null, and WatchAddresses adds that server later.
    /// Without any address there is nothing to connect to, so that is an error, and so is a missing server that the tunnel cannot start without.
    /// </summary>
    /// <param name="required">Peers whose address must be known from the start.</param>
    /// <param name="grace">How long the servers already found wait for the others. The next tunnel waits for our routes for 15 s at most.</param>
    internal static IPEndPoint?[] ResolveAddresses(IReadOnlyList<Peer> peers, Func<Peer, bool> required, Func<Peer, IPEndPoint> resolve, int pause = 1500, int grace = 5000)
    {
        bool finished = false;
        (Peer Peer, Task<(IPEndPoint? Address, InvalidOperationException? Error)> Task)[] all =
            [.. peers.Where(w => w.Host.Length > 0).Select(w => (w, OwnThread(() => Ask(w))))];
        Task[] tasks = [.. all.Select(x => x.Task)];
        if (!Task.WaitAll(tasks, grace))
            while (!CanStart() && !Task.WaitAll(tasks, 100)) { }
        if (all.Length > 0 && !CanStart())
        {
            var failed = all.Where(x => Found(x.Task) == null).ToArray();
            throw failed.OrderByDescending(x => required(x.Peer)).First().Task.Result.Error!;
        }
        Volatile.Write(ref finished, true);   // WatchAddresses asks about the missing ones from now on
        return [.. peers.Select(w => all.Where(x => x.Peer == w).Select(x => Found(x.Task)).FirstOrDefault())];

        static IPEndPoint? Found(Task<(IPEndPoint? Address, InvalidOperationException? Error)> t) => t.IsCompleted ? t.Result.Address : null;

        bool CanStart() => all.Any(x => Found(x.Task) != null) && !all.Any(x => Found(x.Task) == null && required(x.Peer));

        (IPEndPoint?, InvalidOperationException?) Ask(Peer w)
        {
            for (int attempt = 1; ; attempt++)
            {
                try { return (resolve(w), null); }
                catch (InvalidOperationException e) when (attempt >= 5 || Volatile.Read(ref finished)) { return (null, e); }
                catch (InvalidOperationException) { Thread.Sleep(pause); }
            }
        }
    }

    /// <summary>A DNS query may block for many seconds. On shared threads a few dead names would hold up all the other work.</summary>
    private static Task<T> OwnThread<T>(Func<T> work) => Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>The peer that WireGuard sends this network to: the narrowest AllowedIPs, and the last one among equal.</summary>
    internal static Peer? Owner(IEnumerable<Peer> peers, IPNetwork network) =>
        peers.SelectMany(w => w.AllowedIPs.Where(a => a.ContainsNetwork(network)).Select(a => (Peer: w, a.PrefixLength))).Reverse().OrderByDescending(x => x.PrefixLength).FirstOrDefault().Peer;

    /// <summary>
    /// Whether the server has at least 1/8 of all addresses, which is the whole public IPv6. Without its address the tunnel would cut off the internet,
    /// and starting without its routes would send that traffic outside the tunnel. Counts the installed routes, because the internet is often written as many smaller networks.
    /// </summary>
    internal static bool TakesOverInternet(IReadOnlyList<Peer> peers, Peer w, IReadOnlyCollection<IPNetwork> routes) =>
        routes.Distinct().Where(t => !routes.Any(x => x != t && x.ContainsNetwork(t))).GroupBy(t => t.BaseAddress.AddressFamily).Any(g => g.Sum(t => Share(peers, w, t)) >= 0.125);

    /// <summary>The part of all addresses that lies in this network and belongs to the peer, without the narrower networks of the others.</summary>
    private static double Share(IEnumerable<Peer> peers, Peer w, IPNetwork network)
    {
        if (!peers.Any(x => x.AllowedIPs.Any(a => a != network && network.ContainsNetwork(a)))) return Owner(peers, network) == w ? Math.Pow(2, -network.PrefixLength) : 0;
        byte[] upper = network.BaseAddress.GetAddressBytes();
        upper[network.PrefixLength / 8] |= (byte)(0x80 >> network.PrefixLength % 8);
        return Share(peers, w, new IPNetwork(network.BaseAddress, network.PrefixLength + 1)) + Share(peers, w, new IPNetwork(new IPAddress(upper), network.PrefixLength + 1));
    }

    /// <summary>Whether questions to the DNS servers of this computer would go to that server. Then its name could never be resolved.</summary>
    /// <param name="resolvers">DNS servers and the prefix length of the route Windows uses for them now. A narrower route stays in force.</param>
    internal static bool TakesOverDns(IReadOnlyList<Peer> peers, Peer w, IReadOnlyCollection<IPNetwork> routes, IEnumerable<(IPAddress Server, int Prefix)> resolvers) =>
        resolvers.Any(d => routes.Any(t => t.PrefixLength >= d.Prefix && t.Contains(d.Server)) && Owner(peers, IpNetworks.Host(d.Server)) == w);

    private static List<(IPAddress, int)> SystemResolvers()
    {
        List<RouteEntry> routes = RouteTable.ReadAll();
        return [.. NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up).SelectMany(n => n.GetIPProperties().DnsAddresses).Distinct()
            .Select(d => (d, routes.Where(t => t.Network.Contains(d)).Select(t => t.Network.PrefixLength).DefaultIfEmpty(0).Max()))];
    }

    /// <summary>A DNS server behind a latecomer does not answer yet, and Windows would keep asking it, also about that missing address.</summary>
    private void UseDns()
    {
        IPAddress[] ready = [.. _dns.Where(d => Owner(_cfg.Peers, IpNetworks.Host(d)) is not { } w || !_latecomers.Contains(w))];
        if (ready.Length == _dnsInUse.Length && ready.Length > 0) return;
        RouteTable.SetDns(_adapterId, ready, ready.Length > 0 ? _cfg.DnsDomains : []);
        _dnsInUse = ready;
    }

    public List<PeerStatus> ReadStatus()
    {
        List<PeerStatus> state = _adapter.ReadPeers().Peers;
        _liveness.Add(state, Environment.TickCount64, w => w.Endpoint is { } e && !WindowsNetwork.HasRoute(e.Address));
        _wokenPeers.RemoveAll(w =>
        {
            string key = Convert.ToBase64String(w.PublicKey);
            if (state.Find(s => s.Key == key)?.LastHandshakeUtc == null || _liveness.SilentSeconds(key) != null) return false;
            return Keepalive(w, 0);   // as in the configuration
        });
        // A server that went silent is woken the same way as while connecting. Otherwise its return would show only once something sends data again.
        foreach (Peer w in _cfg.Peers.Where(w => w.Keepalive == 0 && w.Host.Length > 0 && !_wokenPeers.Contains(w) && _liveness.SilentSeconds(Convert.ToBase64String(w.PublicKey)) != null))
        {
            if (Keepalive(w, WireGuardNt.WakeKeepalive)) _wokenPeers.Add(w);
        }
        if (_latecomers.Count > 0 || _dnsPending) WelcomeLatecomers(state);
        WatchAddresses(state);
        return state;

        // The read succeeded, so a failed change must not look like a hung tunnel. We will try again in a second.
        bool Keepalive(Peer w, int seconds)
        {
            try { _adapter.SetKeepalive(w.PublicKey, seconds); return true; }
            catch (InvalidOperationException) { return false; }
        }
    }

    /// <summary>The server that has not replied for the longest time, or has not joined yet because its name could not be resolved. A peer without an Endpoint connects when it wants to, so its silence is not an error.</summary>
    /// <returns>AnotherPeerReplies = at least one other peer has a recent handshake and is not silent.</returns>
    public (string Server, long Seconds, bool AnotherPeerReplies)? FindSilentPeer(List<PeerStatus> state)
    {
        var w = _cfg.Peers.Where(x => x.Host.Length > 0).Select(x => (Peer: x, Key: Convert.ToBase64String(x.PublicKey))).Select(x => (x.Peer, x.Key, SilentFor: _liveness.SilentSeconds(x.Key) ?? SecondsWithoutHandshake(x.Peer))).ToList();
        if (w.Where(x => x.SilentFor != null).OrderByDescending(x => x.SilentFor).FirstOrDefault() is not { SilentFor: { } seconds } worst) return null;
        bool others = state.Any(s => s.LastHandshakeUtc is { } u && DateTime.UtcNow - u < TimeSpan.FromSeconds(180) && _liveness.SilentSeconds(s.Key) == null);
        return (worst.Peer.Host.Contains(':') ? $"[{worst.Peer.Host}]:{worst.Peer.Port}" : $"{worst.Peer.Host}:{worst.Peer.Port}", seconds, others);
    }

    /// <summary>A latecomer is silent until its first handshake, because a found address alone does not mean it replies. The first repeated query goes out after 20 s, so an earlier warning would be premature.</summary>
    private long? SecondsWithoutHandshake(Peer w) => _latecomers.Contains(w) && (Environment.TickCount64 - _startedAt) / 1000 is >= 30 and var s ? s : null;

    /// <summary>A handshake may come after WatchAddresses finds the address, or from the server itself when it is the first to call.</summary>
    private void WelcomeLatecomers(List<PeerStatus> state)
    {
        if (_latecomers.RemoveAll(w => state.Find(s => s.Key == Convert.ToBase64String(w.PublicKey))?.LastHandshakeUtc != null) > 0) _dnsPending = true;
        if (!_dnsPending) return;
        int before = _dnsInUse.Length;
        try { UseDns(); }
        catch (InvalidOperationException) { return; }   // we will try again in a second
        _dnsPending = false;
        if (_dnsInUse.Length > before) _log(T("Włączone serwery DNS: ", "DNS servers turned on: ") + string.Join(", ", _dnsInUse.AsEnumerable()) + ".");
    }

    /// <summary>
    /// When handshakes stop, the server may have got a new IP address. A regular client keeps the old one until it is turned on again.
    /// A DNS query may take long, so it runs on a separate thread.
    /// </summary>
    private void WatchAddresses(List<PeerStatus> state)
    {
        long now = Environment.TickCount64;
        if (_nextCheck == 0) _nextCheck = now + 20_000;
        if (now < _nextCheck) return;
        _nextCheck = now + 30_000;
        var suspects = new List<int>();
        for (int i = 0; i < _cfg.Peers.Count; i++)
        {
            Peer w = _cfg.Peers[i];
            if (w.Host.Length == 0 || IPAddress.TryParse(w.Host, out _)) continue;
            DateTime? u = state.FirstOrDefault(s => s.Key == Convert.ToBase64String(w.PublicKey))?.LastHandshakeUtc;
            if (u == null || DateTime.UtcNow - u > TimeSpan.FromSeconds(150)) suspects.Add(i);
        }
        _ = RefreshAddresses(suspects, _resolving, i => ResolveAddress(_cfg.Peers[i]), UseAddress);

        void UseAddress(int i, IPEndPoint fresh)
        {
            if (fresh.Equals(_addresses[i])) return;
            _adapter.SetEndpoint(_cfg.Peers[i].PublicKey, fresh);
            _log(_addresses[i] == null
                ? T($"Znaleziono adres serwera {_cfg.Peers[i].Host}: {fresh.Address}. Dołączam go do tunelu.", $"Found the address of the server {_cfg.Peers[i].Host}: {fresh.Address}. Adding it to the tunnel.")
                : T($"Serwer {_cfg.Peers[i].Host} ma nowy adres {fresh.Address} (był {_addresses[i]?.Address}).", $"The server {_cfg.Peers[i].Host} has a new address {fresh.Address} (was {_addresses[i]?.Address})."));
            _addresses[i] = fresh;
        }
    }

    /// <summary>Each peer separately, so a name that cannot be resolved or takes long does not hold back the others.</summary>
    /// <param name="busy">1 = the previous query about this peer is still running.</param>
    internal static Task RefreshAddresses(IEnumerable<int> peers, int[] busy, Func<int, IPEndPoint> resolve, Action<int, IPEndPoint> use) =>
        Task.WhenAll(peers.Where(i => Interlocked.Exchange(ref busy[i], 1) == 0).Select(i => OwnThread(() =>
        {
            try { use(i, resolve(i)); }
            catch (InvalidOperationException) { /* no internet or no such name; we will try again in half a minute */ }
            finally { Volatile.Write(ref busy[i], 0); }
            return true;
        })));

    public void Dispose() => _adapter.Dispose();
}
