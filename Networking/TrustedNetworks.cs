// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Serialization;

namespace FrogVXLAN.Networking;

/// <summary>
/// A remembered network, for example at work. It is recognized by the gateway's MAC and address together: the MAC alone may be the same in a guest network
/// or on routers with VRRP, and many routers use the same address.
/// </summary>
public sealed class TrustedNetwork
{
    [JsonPropertyName("id")] public Guid Id { get; set; } = Guid.NewGuid();
    [JsonPropertyName("nazwa")] public string Name { get; set; } = "";
    [JsonPropertyName("mac")] public string Mac { get; set; } = "";
    [JsonPropertyName("brama")] public string Gateway { get; set; } = "";
    [JsonPropertyName("wifi")] public string Wifi { get; set; } = "";

    /// <summary>The Wi-Fi name is enough, regardless of the router.</summary>
    [JsonPropertyName("poWifi")] public bool MatchByWifiName { get; set; }

    public bool Matches(NetworkPlace m) => Mac.Length > 0 && Mac == m.Mac && Gateway == m.Gateway || MatchByWifiName && Wifi.Length > 0 && Wifi == m.Wifi;

    [JsonIgnore] public string Description => $"Router {Gateway}, MAC {Mac}" + (MatchByWifiName ? T($" albo Wi-Fi „{Wifi}”", $" or Wi-Fi “{Wifi}”") : "");
}

/// <summary>One connection of the computer to a network.</summary>
/// <param name="Mac">Empty = the router has not replied yet, <see cref="NoMac"/> = this kind of link has none.</param>
public sealed record NetworkPlace(string Adapter, string Gateway, string Mac, string Wifi)
{
    public const string NoMac = "-";
    public bool CanRemember => Mac.Length > 1;
}

/// <summary>Networks the computer is really connected to. Tunnel adapters are left out: the VXLAN adapter has the gateway of a remote router.</summary>
public static unsafe partial class NetworkSurroundings
{
    /// <param name="wifi">Read the Wi-Fi name too. Newer Windows treats this as asking for the location, so only when needed.</param>
    public static List<NetworkPlace> Read(bool wifi)
    {
        var list = new List<NetworkPlace>();
        foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || !IsCandidateAdapter(ni.NetworkInterfaceType, ni.Name, ni.Description)) continue;
            IPAddress[] gateways = [.. ni.GetIPProperties().GatewayAddresses.Select(g => g.Address)];
            if (gateways.Length == 0) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Ppp or NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2)
            {
                list.Add(new NetworkPlace(ni.Name, gateways[0].ToString(), NetworkPlace.NoMac, ""));
                continue;
            }
            IPAddress[] v4 = [.. gateways.Where(b => b.AddressFamily == AddressFamily.InterNetwork && !b.Equals(IPAddress.Any))];
            string name = wifi && ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 && Guid.TryParse(ni.Id, out Guid id) ? WifiName(id) : "";
            foreach (IPAddress b in v4.Length > 0 ? v4 : gateways.Where(b => b.AddressFamily == AddressFamily.InterNetworkV6).Take(1))
                list.Add(new NetworkPlace(ni.Name, new IPAddress(b.GetAddressBytes()).ToString(), ReadMac(AdapterIndex(ni, b.AddressFamily), b), name));
        }
        return list;
    }

    internal static bool IsCandidateAdapter(NetworkInterfaceType type, string name, string description) =>
        type is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) && name != AdapterInstaller.AdapterName
        && !new[] { "WireGuard", "WireSock", "Wintun", "TAP-" }.Any(t => description.Contains(t, StringComparison.OrdinalIgnoreCase));

    private static int AdapterIndex(NetworkInterface ni, AddressFamily family)
    {
        try { return family == AddressFamily.InterNetwork ? WindowsNetwork.IPv4Index(ni) : ni.GetIPProperties().GetIPv6Properties()?.Index ?? 0; }
        catch (NetworkInformationException) { return 0; }
    }

    [LibraryImport("iphlpapi.dll")] private static partial int GetIpNetEntry2(byte* row);
    [LibraryImport("iphlpapi.dll")] private static partial int ResolveIpNetEntry2(byte* row, byte* source);

    /// <summary>The router's MAC on the given adapter: from the Windows cache or, when that is not fresh, by asking the router. May take a few seconds. Empty = no reply.</summary>
    private static string ReadMac(int adapter, IPAddress gateway)
    {
        byte* w = stackalloc byte[88];   // MIB_IPNET_ROW2 (netioapi.h)
        new Span<byte>(w, 88).Clear();
        bool v4 = gateway.AddressFamily == AddressFamily.InterNetwork;
        *(ushort*)w = (ushort)gateway.AddressFamily;
        gateway.TryWriteBytes(new Span<byte>(w + (v4 ? 4 : 8), v4 ? 4 : 16), out _);
        *(int*)(w + 28) = adapter;
        const int reachable = 5;   // NL_NEIGHBOR_STATE; asking clears the entry, so do not ask without need
        if ((GetIpNetEntry2(w) != 0 || *(int*)(w + 76) < reachable) && ResolveIpNetEntry2(w, null) != 0) return "";
        int n = *(int*)(w + 72);
        return n is < 1 or > 32 || new ReadOnlySpan<byte>(w + 40, n).IndexOfAnyExcept((byte)0) < 0 ? "" : Convert.ToHexString(new ReadOnlySpan<byte>(w + 40, n)).Chunk(2).Select(c => new string(c)).Aggregate((a, b) => a + ":" + b);
    }

    [LibraryImport("wlanapi.dll")] private static partial int WlanOpenHandle(uint version, nint _, uint* negotiated, nint* handle);
    [LibraryImport("wlanapi.dll")] private static partial int WlanCloseHandle(nint handle, nint _);
    [LibraryImport("wlanapi.dll")] private static partial int WlanQueryInterface(nint handle, Guid* adapter, int opcode, nint _, uint* count, byte** data, int* type);
    [LibraryImport("wlanapi.dll")] private static partial void WlanFreeMemory(void* p);

    /// <summary>A Wi-Fi name is arbitrary bytes. Those that are not text stay as numbers, so that two different names never look the same.</summary>
    internal static string Decode(ReadOnlySpan<byte> name)
    {
        try { return new UTF8Encoding(false, true).GetString(name); }
        catch (DecoderFallbackException) { return "0x" + Convert.ToHexString(name); }
    }

    private static string WifiName(Guid adapter)
    {
        const int currentConnection = 7, nameLength = 520;   // in WLAN_CONNECTION_ATTRIBUTES: state, mode and profile name, then DOT11_SSID
        try
        {
            uint u, count;
            nint h;
            if (WlanOpenHandle(2, 0, &u, &h) != 0) return "";
            try
            {
                byte* d;
                if (WlanQueryInterface(h, &adapter, currentConnection, 0, &count, &d, null) != 0) return "";   // also when location is turned off in Windows
                try { return count < nameLength + 36 ? "" : Decode(new ReadOnlySpan<byte>(d + nameLength + 4, (int)Math.Min(32, *(uint*)(d + nameLength)))); }
                finally { WlanFreeMemory(d); }
            }
            finally { _ = WlanCloseHandle(h, 0); }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return ""; }   // WinPE and Windows Server without Wi-Fi
    }
}

/// <summary>
/// Watches which networks the computer is in. A change is announced only when two readings say the same, and a reply from the router
/// is awaited for a dozen or so seconds. Until then the previous reading holds, so a short break switches nothing.
/// </summary>
public sealed class NetworkSensor
{
    private const int FastInterval = 2000, SteadyInterval = 30_000, RouterTimeout = 15_000;

    internal Func<bool, List<NetworkPlace>> Read = NetworkSurroundings.Read;
    private string? _candidate, _awaitedKey;
    private long _nextRead, _waitingSince;
    private int _busy, _changes;

    /// <summary>Null = not known yet. An empty list = no network.</summary>
    public volatile IReadOnlyList<NetworkPlace>? Places;

    /// <summary>Grows with every announced change.</summary>
    public volatile int Version;

    /// <summary>Windows reported a network change. From any thread.</summary>
    public void NotifyChange()
    {
        Interlocked.Increment(ref _changes);
        Interlocked.Exchange(ref _nextRead, 0);
    }

    public void Tick(bool wifi)
    {
        if (Environment.TickCount64 < Interlocked.Read(ref _nextRead) || Interlocked.Exchange(ref _busy, 1) == 1) return;
        int changes = Volatile.Read(ref _changes);
        Task.Run(() =>
        {
            int delay = FastInterval;
            try
            {
                List<NetworkPlace> m = Read(wifi);
                if (changes == Volatile.Read(ref _changes)) delay = Accept(m, Environment.TickCount64);   // otherwise this is a reading from before the change
            }
            catch (Exception e) when (e is NetworkInformationException or System.ComponentModel.Win32Exception) { /* the adapter has just disappeared */ }
            finally
            {
                Interlocked.Exchange(ref _nextRead, Environment.TickCount64 + delay);
                if (changes != Volatile.Read(ref _changes)) Interlocked.Exchange(ref _nextRead, 0);
                Interlocked.Exchange(ref _busy, 0);
            }
        });
    }

    /// <summary>Returns in how many milliseconds to read again.</summary>
    internal int Accept(List<NetworkPlace> m, long now)
    {
        // Without a MAC it is unknown which network this is. An IPv6 gateway alone says nothing either, because IPv4 from DHCP may arrive a moment later.
        NetworkPlace[] uncertain = [.. m.Where(x => x.Mac.Length == 0 || x.Mac != NetworkPlace.NoMac && x.Gateway.Contains(':'))];
        if (uncertain.Length > 0)
        {
            string n = string.Join('|', uncertain.Select(x => x.Adapter + x.Gateway));
            if (n != _awaitedKey) (_awaitedKey, _waitingSince) = (n, now);
            if (now - _waitingSince < RouterTimeout) return FastInterval;
        }
        else _awaitedKey = null;
        string key = string.Join('|', m.Select(x => x.ToString()).Order());
        if (key != _candidate)
        {
            _candidate = key;
            return FastInterval;
        }
        if (Places is not { } before || string.Join('|', before.Select(x => x.ToString()).Order()) != key)
        {
            Places = m;
            Version++;
        }
        return uncertain.Any(x => x.Mac.Length == 0) ? FastInterval * 2 : SteadyInterval;
    }

    /// <summary>Which of the given networks is present now. First value: true = present, false = the computer is somewhere else, null = unknown or no network.</summary>
    public (bool? Trusted, string Name) Check(IReadOnlyCollection<TrustedNetwork> networks)
    {
        if (Places is not { Count: > 0 } m) return (null, "");
        if (networks.FirstOrDefault(s => m.Any(s.Matches)) is { } exists) return (true, exists.Name);
        return (m.All(x => x.Mac.Length == 0) ? null : false, "");   // no router replies, so there is no internet anyway
    }
}

/// <summary>The memory of one tunnel: where it was last, and whether the user has decided about it since.</summary>
public sealed class NetworkRule
{
    public bool? Trusted { get; private set; }

    /// <summary>The user connected or disconnected it. Holds until a trusted network is entered or left.</summary>
    public bool IsManual { get; private set; }

    public void MarkManual() => IsManual = true;
    public void Reset() => (Trusted, IsManual) = (null, false);

    /// <summary>True = the computer has just entered or left (or this has become known for the first time).</summary>
    public bool Update(bool? now)
    {
        if (now is not { } t || t == Trusted) return false;
        if (Trusted != null) IsManual = false;
        Trusted = t;
        return true;
    }
}
