// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Buffers.Binary;
using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace FrogVXLAN.Networking;

public sealed record VxlanStatus(string Text, bool Works, string AdapterAddress);

/// <summary>Puts everything together: the adapter, its settings, the firewall, the tunnel and watching the path to the VTEP.</summary>
public sealed class VxlanConnection : IDisposable
{
    private const int ERROR_NOT_FOUND = 1168;

    private readonly IPAddress _vtep;
    private readonly Action<string> _log;
    private readonly Guid _adapterId;
    private readonly int _adapterIndex;
    private readonly string _pathName;
    private readonly VxlanTunnel _tunnel;
    private readonly Lock _syncRoot = new();
    private readonly HashSet<string> _reported = [];
    private NetworkRoute? _route;
    private string _address = "";
    private bool _closed;

    public int Mtu { get; }
    public TunnelCounters Counters => _tunnel.Counters;

    /// <summary>Takes up to a few seconds; call outside the window thread.</summary>
    /// <param name="wireGuard">The index of the WireGuard adapter of the same tunnel. Null = VXLAN alone, which may take any path.</param>
    public VxlanConnection(VxlanSettings cfg, Action<string> log, int? wireGuard = null)
    {
        _log = log;
        _vtep = IPAddress.Parse(cfg.Vtep);
        _adapterId = AdapterInstaller.Find()
            ?? throw new InvalidOperationException(T("Nie ma jeszcze karty VXLAN. Załóż ją w ustawieniach.", "There is no VXLAN adapter yet. Create it in Settings."));

        NetworkRoute? path = WindowsNetwork.FindRoute(_vtep);
        for (int i = 0; i < 20 && !IsOnPath(path, wireGuard); i++)   // right after the adapter is created Windows may not know its routes yet
        {
            Thread.Sleep(250);
            path = WindowsNetwork.FindRoute(_vtep);
        }
        NetworkRoute route = path
            ?? throw new InvalidOperationException(T($"Windows nie zna drogi do {_vtep}. Sprawdź, czy tunel WireGuard jest włączony.", $"Windows has no route to {_vtep}. Check that the WireGuard tunnel is on."));
        if (!IsOnPath(route, wireGuard))
            throw new InvalidOperationException(T($"Adres routera {_vtep} nie prowadzi przez ten tunel WireGuard, tylko przez {route.Name}. VXLAN poszedłby bez jego szyfrowania, więc nie łączę. Zaznacz w tunelu, żeby przez WireGuard szedł tylko VXLAN, albo dodaj ten adres do kierowanych w tunel.", $"The router address {_vtep} does not go through this WireGuard tunnel but through {route.Name}. VXLAN would travel without its encryption, so it was not connected. Set the tunnel to send only VXLAN through WireGuard, or add this address to those sent through the tunnel."));
        _route = route;
        _pathName = route.Name;
        log(T($"Droga do {_vtep}: {route.Name} ({route.Description}), mój adres {route.Path.LocalAddress}.", $"Route to {_vtep}: {route.Name} ({route.Description}), my address {route.Path.LocalAddress}."));
        if (!route.WireGuard)
            log(T("UWAGA: ta droga nie prowadzi przez WireGuard, więc ruch w tunelu nie jest szyfrowany. W domu do testu to wystarczy, poza domem nie.", "WARNING: this route does not go through WireGuard, so the traffic is not encrypted. That is fine for a test at home, but not elsewhere."));
        int mtu = Mtu = cfg.Mtu != 0 ? cfg.Mtu : Math.Min(1500, (route.Mtu == 0 ? 1420 : route.Mtu) - Vxlan.Overhead);
        if (route.Mtu != 0 && route.Mtu < mtu + Vxlan.Overhead)
            log(T($"UWAGA: MTU {mtu} nie mieści się w {route.Name} (MTU {route.Mtu}). Pełne pakiety będą dzielone; ustaw najwyżej {route.Mtu - Vxlan.Overhead}.", $"WARNING: MTU {mtu} does not fit in {route.Name} (MTU {route.Mtu}). Full packets will be fragmented; set at most {route.Mtu - Vxlan.Overhead}."));

        var adapter = new TapAdapter(_adapterId);
        VxlanTunnel? tunnel = null;
        try
        {
            log(T($"Karta otwarta, sterownik TAP {adapter.DriverVersion}.", $"Adapter opened, TAP driver {adapter.DriverVersion}."));
            _adapterIndex = ConfigureAdapter(mtu);
            WindowsNetwork.AddFirewallRule(cfg.Port, _vtep);
            tunnel = new VxlanTunnel(adapter, new IPEndPoint(_vtep, cfg.Port), cfg.Vni, cfg.Port);
            tunnel.Start(route.Path);
            adapter.ConnectCable();
        }
        catch (Exception e)
        {
            if (tunnel != null) tunnel.Dispose(); else adapter.Dispose();
            WindowsNetwork.RemoveFirewallRule();
            if (e is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse or SocketError.AccessDenied })
                throw new InvalidOperationException(T($"Port UDP {cfg.Port} jest zajęty przez inny program.", $"UDP port {cfg.Port} is in use by another program."), e);
            throw;
        }
        _tunnel = tunnel;
        log(T($"Tunel otwarty: VNI {cfg.Vni}, port {cfg.Port}, MTU karty {mtu}.", $"Tunnel open: VNI {cfg.Vni}, port {cfg.Port}, adapter MTU {mtu}."));
    }

    internal static bool IsOnPath(NetworkRoute? t, int? wireGuard) => wireGuard == null || t?.Path.InterfaceIndex == wireGuard;

    private int ConfigureAdapter(int mtu)
    {
        // Right after the adapter is created the IP stack may not know it yet.
        for (int attempt = 0; ; attempt++)
        {
            int index = FindInterface() is { } ni ? WindowsNetwork.IPv4Index(ni) : 0;
            try
            {
                if (index == 0) throw new InvalidOperationException(T("Karta FrogVXLAN nie ma włączonego protokołu IPv4.", "IPv4 is not enabled on the FrogVXLAN adapter."));
                WindowsNetwork.ApplyVxlan(index, AddressFamily.InterNetwork, mtu);
                // IPv6 does not go below 1280; when it is disabled on the adapter, there is nothing to set.
                try { WindowsNetwork.ApplyVxlan(index, AddressFamily.InterNetworkV6, Math.Max(1280, mtu)); }
                catch (Win32Exception e) when (e.NativeErrorCode == ERROR_NOT_FOUND) { }
                return index;
            }
            catch (Exception e) when (attempt < 20 && e is Win32Exception or InvalidOperationException) { Thread.Sleep(250); }
        }
    }

    private NetworkInterface? FindInterface() => NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(IsMyAdapter);

    private bool IsMyAdapter(NetworkInterface ni) => Guid.TryParse(ni.Id, out Guid g) && g == _adapterId;

    private void ReportOnce(string key, string text)
    {
        if (_reported.Add(key)) _log(text);
    }

    /// <summary>Called every second outside the window thread: watches the path to the VTEP and collects the state to show.</summary>
    public VxlanStatus Check()
    {
        lock (_syncRoot)
        {
            if (_closed) return new(T("Rozłączony", "Disconnected"), false, "");
            WatchPath();
            CheckAddress();
        }
        if (_route == null) return new(T($"Wstrzymany: nie ma drogi do {_vtep} przez {_pathName}", $"Paused: no route to {_vtep} through {_pathName}"), false, _address);
        long lastSeen = Volatile.Read(ref Counters.LastReceived);
        if (lastSeen == 0) return new(T("Tunel otwarty, druga strona jeszcze nic nie przysłała", "Tunnel open, the other side has not sent anything yet"), false, _address);
        long seconds = (Environment.TickCount64 - lastSeen) / 1000;
        return new(T($"Działa przez {_pathName}, ostatnia ramka {(seconds < 2 ? "przed chwilą" : $"{seconds} s temu")}", $"Working through {_pathName}, last frame {(seconds < 2 ? "just now" : $"{seconds} s ago")}"), true, _address);
    }

    /// <summary>
    /// The tunnel works only on the interface it was turned on with. After WireGuard is turned off, Windows would send the same
    /// packets through a regular adapter, unencrypted, so the tunnel is paused until the path returns.
    /// </summary>
    private void WatchPath()
    {
        NetworkRoute? now = WindowsNetwork.FindRoute(_vtep);
        if (now != null && now.Path.InterfaceIndex == _adapterIndex)
            ReportOnce("loop", T("UWAGA: sieć po drugiej stronie obejmuje adres VTEP-a, więc Windows kieruje go w sam tunel.", "WARNING: the network on the other side contains the VTEP address, so Windows sends it into the tunnel itself."));
        if (now != null && !now.Name.Equals(_pathName, StringComparison.OrdinalIgnoreCase)) now = null;
        if (now?.Path == _route?.Path) return;

        try
        {
            _tunnel.SetPath(now?.Path);
            _route = now;
            _log(now == null
                ? T($"Droga do {_vtep} przez {_pathName} zniknęła, tunel wstrzymany.", $"The route to {_vtep} through {_pathName} is gone, tunnel paused.")
                : T($"Droga do {_vtep} przez {now.Name} jest, mój adres {now.Path.LocalAddress}. Tunel wznowiony.", $"The route to {_vtep} through {now.Name} is available, my address {now.Path.LocalAddress}. Tunnel resumed."));
        }
        catch (SocketException e)
        {
            _route = null;   // we will try again in a second
            ReportOnce("socket" + e.ErrorCode, T("Nie udało się otworzyć gniazda: ", "Could not open the socket: ") + e.Message);
        }
    }

    private void CheckAddress()
    {
        NetworkInterface[] all = NetworkInterface.GetAllNetworkInterfaces();
        UnicastIPAddressInformation? mine = all.FirstOrDefault(IsMyAdapter) is { } k ? FindIPv4Address(k) : null;
        string text = mine == null ? "" : $"{mine.Address}/{mine.PrefixLength}";
        if (text == _address) return;
        _address = text;
        if (mine == null) return;
        _log(mine.Address.ToString().StartsWith("169.254.")
            ? T($"Karta ma adres zastępczy {text} i czeka na serwer DHCP po drugiej stronie.", $"The adapter has the fallback address {text} and is waiting for the DHCP server on the other side.")
            : T($"Karta ma adres {text}.", $"The adapter has the address {text}."));

        foreach (NetworkInterface ni in all)
        {
            if (IsMyAdapter(ni) || ni.OperationalStatus != OperationalStatus.Up || FindIPv4Address(ni) is not { } other) continue;
            if (IsSameNetwork(mine.Address, other.Address, Math.Min(mine.PrefixLength, other.PrefixLength)))
                _log(T($"UWAGA: karta FrogVXLAN i {ni.Name} są w tej samej sieci. Ruch do niej pójdzie przez {ni.Name}, a nie przez tunel.", $"WARNING: the FrogVXLAN adapter and {ni.Name} are on the same network. Traffic to it will go through {ni.Name}, not through the tunnel."));
        }
    }

    private static UnicastIPAddressInformation? FindIPv4Address(NetworkInterface ni) =>
        ni.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);

    public static bool IsSameNetwork(IPAddress a, IPAddress b, int prefix)
    {
        if (prefix <= 0) return true;
        uint mask = uint.MaxValue << (32 - prefix);
        return (Mask(a) & mask) == (Mask(b) & mask);

        static uint Mask(IPAddress x) => BinaryPrimitives.ReadUInt32BigEndian(x.GetAddressBytes());
    }

    public void Dispose()
    {
        lock (_syncRoot)
        {
            if (_closed) return;
            _closed = true;
            _tunnel.Dispose();
            WindowsNetwork.RemoveFirewallRule();
        }
        _log(T("Rozłączono: karta odłączona, reguła zapory usunięta.", "Disconnected: adapter detached, firewall rule removed."));
    }
}
