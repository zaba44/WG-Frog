// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net;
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
    private int _resolving;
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
        _addresses = ResolveAddresses(cfg.Peers, w => TakesOverInternet(w, routes), ResolveAddress);
        foreach (Peer w in cfg.Peers.Where((w, i) => w.Host.Length > 0 && _addresses[i] == null))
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
            IPAddress[] servers = dns ? [.. cfg.Dns.Where(d => !cfg.Routes.Any(t => t.Contains(d)) || routes.Any(t => t.Contains(d)))] : [];
            RouteTable.SetDns(id, servers, servers.Length > 0 ? cfg.DnsDomains : []);
            if (cfg.Dns.Count > servers.Length) log(T("Serwery DNS z konfiguracji pominięte: ", "DNS servers from the configuration skipped: ") + string.Join(", ", cfg.Dns.Except(servers)) + ".");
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
    /// Addresses of all servers. A name that cannot be resolved gives null, and WatchAddresses adds that server later.
    /// Without any address there is nothing to connect to, so that is an error, and so is a missing server that the tunnel cannot start without.
    /// </summary>
    /// <param name="required">Peers whose address must be known from the start.</param>
    internal static IPEndPoint?[] ResolveAddresses(IReadOnlyList<Peer> peers, Func<Peer, bool> required, Func<Peer, IPEndPoint> resolve, int pause = 1500)
    {
        var found = new IPEndPoint?[peers.Count];
        var errors = new InvalidOperationException?[peers.Count];
        for (int attempt = 1; ; attempt++)
        {
            // At the same time, so that one dead name does not add its waiting time to the others.
            int[] missing = [.. Enumerable.Range(0, peers.Count).Where(i => peers[i].Host.Length > 0 && found[i] == null)];
            Task.WhenAll(missing.Select(i => Task.Run(() =>
            {
                try { found[i] = resolve(peers[i]); }
                catch (InvalidOperationException e) { errors[i] = e; }
            }))).GetAwaiter().GetResult();
            missing = [.. missing.Where(i => found[i] == null)];
            if (missing.Length == 0) return found;

            bool canStart = found.Any(x => x != null) && !missing.Any(i => required(peers[i]));
            if (canStart && attempt >= 2) return found;
            if (attempt >= 5) throw errors[missing.FirstOrDefault(i => required(peers[i]), missing[0])]!;
            Thread.Sleep(pause);
        }
    }

    /// <summary>
    /// A server that takes over almost all traffic. Routes to it without its address would cut off the internet,
    /// and with it the DNS needed to find that address. "Everything except private networks" lists start with 0.0.0.0/5.
    /// </summary>
    internal static bool TakesOverInternet(Peer w, IReadOnlyCollection<IPNetwork> routes) => w.AllowedIPs.Any(IsWide) && routes.Any(IsWide);

    private static bool IsWide(IPNetwork n) => n.PrefixLength <= (n.BaseAddress.AddressFamily == AddressFamily.InterNetwork ? 7 : 3);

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
        WatchAddresses(state);
        return state;

        // The read succeeded, so a failed change must not look like a hung tunnel. We will try again in a second.
        bool Keepalive(Peer w, int seconds)
        {
            try { _adapter.SetKeepalive(w.PublicKey, seconds); return true; }
            catch (InvalidOperationException) { return false; }
        }
    }

    /// <summary>The server that has not replied for the longest time, or whose name still cannot be resolved. A peer without an Endpoint connects when it wants to, so its silence is not an error.</summary>
    /// <returns>AnotherPeerReplies = at least one other peer has a recent handshake and is not silent.</returns>
    public (string Server, long Seconds, bool AnotherPeerReplies)? FindSilentPeer(List<PeerStatus> state)
    {
        var w = _cfg.Peers.Where(x => x.Host.Length > 0).Select(x => (Peer: x, Key: Convert.ToBase64String(x.PublicKey))).Select(x => (x.Peer, x.Key, SilentFor: _liveness.SilentSeconds(x.Key) ?? SecondsWithoutAddress(x.Peer))).ToList();
        if (w.Where(x => x.SilentFor != null).OrderByDescending(x => x.SilentFor).FirstOrDefault() is not { SilentFor: { } seconds } worst) return null;
        bool others = state.Any(s => s.LastHandshakeUtc is { } u && DateTime.UtcNow - u < TimeSpan.FromSeconds(180) && _liveness.SilentSeconds(s.Key) == null);
        return (worst.Peer.Host.Contains(':') ? $"[{worst.Peer.Host}]:{worst.Peer.Port}" : $"{worst.Peer.Host}:{worst.Peer.Port}", seconds, others);
    }

    /// <summary>The first repeated query goes out after 20 s, so an earlier warning would be premature.</summary>
    private long? SecondsWithoutAddress(Peer w) =>
        _addresses[_cfg.Peers.IndexOf(w)] == null && (Environment.TickCount64 - _startedAt) / 1000 is >= 30 and var s ? s : null;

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
        if (suspects.Count == 0 || Interlocked.Exchange(ref _resolving, 1) == 1) return;
        Task.Run(() =>
        {
            try { RefreshAddresses(suspects, i => ResolveAddress(_cfg.Peers[i]), UseAddress); }
            finally { Volatile.Write(ref _resolving, 0); }
        });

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

    /// <summary>A name that cannot be resolved skips only its own peer. The others may have got a new address in the meantime.</summary>
    internal static void RefreshAddresses(IEnumerable<int> peers, Func<int, IPEndPoint> resolve, Action<int, IPEndPoint> use)
    {
        foreach (int i in peers)
        {
            try { use(i, resolve(i)); }
            catch (InvalidOperationException) { /* no internet or no such name; we will try again in half a minute */ }
        }
    }

    public void Dispose() => _adapter.Dispose();
}
