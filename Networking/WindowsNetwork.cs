// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace FrogVXLAN.Networking;

/// <summary>The interface through which Windows sends packets to the VTEP.</summary>
public sealed record NetworkRoute(NetworkPath Path, string Name, string Description, int Mtu)
{
    public bool WireGuard => Description.Contains("WireGuard", StringComparison.OrdinalIgnoreCase)
                          || Description.Contains("WireSock", StringComparison.OrdinalIgnoreCase);
}

public sealed record IpParameters(int Metric, int Mtu, bool IgnoreDefaultRoute);

/// <summary>Routes, MTU, metric and the firewall rule.</summary>
public static unsafe partial class WindowsNetwork
{
    /// <summary>Higher than any regular adapter, so that the tunnel is never preferred over one.</summary>
    public const int Metric = 9000;

    // Rules are removed by name, so the service has its own. Otherwise closing the window would take them away from the service's running tunnels.
    private static readonly string OwnerSuffix = Service.ServiceInstaller.IsRunningFromServiceCopy ? ", usluga)" : ")";
    private static readonly string RuleName = "FrogVXLAN (odbior VXLAN" + OwnerSuffix, WireGuardRuleName = "FrogVXLAN (WireGuard" + OwnerSuffix;

    // MIB_IPINTERFACE_ROW (netioapi.h), 168 bytes. We change a few fields; the rest goes back as it came.
    private const int RowSize = 168, OffsetIndex = 16, OffsetAutoMetric = 44, OffsetRouterDiscovery = 52, OffsetDadTransmits = 56, OffsetSitePrefix = 144,
                      OffsetMetric = 148, OffsetMtu = 152, OffsetIgnoreDefault = 166;

    [LibraryImport("iphlpapi.dll")] private static partial void InitializeIpInterfaceEntry(byte* row);
    [LibraryImport("iphlpapi.dll")] private static partial int GetIpInterfaceEntry(byte* row);
    [LibraryImport("iphlpapi.dll")] private static partial int SetIpInterfaceEntry(byte* row);
    [LibraryImport("iphlpapi.dll")]
    private static partial int GetBestRoute2(ulong* luid, uint index, byte* source, byte* target, uint options, byte* route, byte* bestSource);

    /// <summary>The best route to an address, or null when there is none.</summary>
    public static NetworkRoute? FindRoute(IPAddress target)
    {
        byte* address = stackalloc byte[28];   // SOCKADDR_INET
        byte* source = stackalloc byte[28];
        byte* row = stackalloc byte[104];   // MIB_IPFORWARD_ROW2
        new Span<byte>(address, 28).Clear();
        *(ushort*)address = (ushort)AddressFamily.InterNetwork;
        target.TryWriteBytes(new Span<byte>(address + 4, 4), out _);
        if (GetBestRoute2(null, 0, null, address, 0, row, source) != 0) return null;

        int index = *(int*)(row + 8);
        var mine = new IPAddress(new ReadOnlySpan<byte>(source + 4, 4));
        NetworkInterface? ni = FindInterface(index);
        int mtu = ReadParameters(index, AddressFamily.InterNetwork)?.Mtu ?? 0;
        if (mtu < 0) mtu = 0;   // the loopback has 4294967295, meaning no limit
        return new NetworkRoute(new NetworkPath(mine, index), ni?.Name ?? T($"interfejs {index}", $"interface {index}"), ni?.Description ?? "", mtu);
    }

    /// <summary>Just the answer, without looking up the adapter, because every tunnel asks every second.</summary>
    public static bool HasRoute(IPAddress target)
    {
        byte* address = stackalloc byte[28], source = stackalloc byte[28], row = stackalloc byte[104];
        bool v4 = target.AddressFamily == AddressFamily.InterNetwork;
        new Span<byte>(address, 28).Clear();
        *(ushort*)address = (ushort)target.AddressFamily;
        target.TryWriteBytes(new Span<byte>(address + (v4 ? 4 : 8), v4 ? 4 : 16), out _);
        return GetBestRoute2(null, 0, null, address, 0, row, source) == 0;
    }

    public static NetworkInterface? FindInterface(int index)
    {
        foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            if (IPv4Index(ni) == index) return ni;
        return null;
    }

    public static int IPv4Index(NetworkInterface ni)
    {
        try { return ni.GetIPProperties().GetIPv4Properties()?.Index ?? 0; }
        catch (NetworkInformationException) { return 0; }
    }

    private static int LoadRow(int index, AddressFamily family, byte* w)
    {
        InitializeIpInterfaceEntry(w);
        *(ushort*)w = (ushort)family;
        *(int*)(w + OffsetIndex) = index;
        return GetIpInterfaceEntry(w);
    }

    public static IpParameters? ReadParameters(int index, AddressFamily family)
    {
        byte* w = stackalloc byte[RowSize];
        if (LoadRow(index, family, w) != 0) return null;
        return new IpParameters(*(int*)(w + OffsetMetric), *(int*)(w + OffsetMtu), w[OffsetIgnoreDefault] != 0);
    }

    /// <summary>
    /// MTU, a fixed high metric and ignoring the default route. A default route from DHCP (or from IPv6 advertisements)
    /// could take over the traffic the tunnel itself runs on. Windows still shows it in the routing table but does not use it.
    /// </summary>
    public static void ApplyVxlan(int index, AddressFamily family, int mtu)
    {
        byte* w = stackalloc byte[RowSize];
        int error = LoadRow(index, family, w);
        if (error == 0)
        {
            if (family == AddressFamily.InterNetwork) *(int*)(w + OffsetSitePrefix) = 0;   // required by SetIpInterfaceEntry
            w[OffsetAutoMetric] = 0;
            *(int*)(w + OffsetMetric) = Metric;
            *(int*)(w + OffsetMtu) = mtu;
            w[OffsetIgnoreDefault] = 1;
            error = SetIpInterfaceEntry(w);
        }
        if (error != 0) throw new Win32Exception(error);
    }

    /// <summary>The WireGuard adapter: automatic metric, or 0 when the tunnel carries the whole internet; no router discovery and no duplicate address detection.</summary>
    public static void ApplyWireGuard(int index, AddressFamily family, int mtu, bool isDefault)
    {
        byte* w = stackalloc byte[RowSize];
        for (int attempt = 0; ; attempt++)
        {
            int error = LoadRow(index, family, w);
            if (error == 0)
            {
                if (family == AddressFamily.InterNetwork) *(int*)(w + OffsetSitePrefix) = 0;
                w[OffsetAutoMetric] = (byte)(isDefault ? 0 : 1);
                if (isDefault) *(int*)(w + OffsetMetric) = 0;
                *(int*)(w + OffsetMtu) = mtu;
                *(int*)(w + OffsetRouterDiscovery) = 0;
                *(int*)(w + OffsetDadTransmits) = 0;
                error = SetIpInterfaceEntry(w);
            }
            if (error == 0) return;
            if (attempt == 40)
            {
                if (family == AddressFamily.InterNetworkV6) return;   // IPv6 may be disabled in Windows
                throw new Win32Exception(error);
            }
            Thread.Sleep(family == AddressFamily.InterNetworkV6 ? 25 : 100);
        }
    }

    /// <summary>
    /// The router sends VXLAN from varying ports, so the Windows firewall does not recognize the reply and would drop it without a rule.
    /// The rule covers only this program, this port and the VTEP address.
    /// </summary>
    public static void AddFirewallRule(int port, IPAddress vtep)
    {
        RemoveFirewallRule();
        var (code, text) = Run("netsh.exe", "advfirewall", "firewall", "add", "rule", "name=" + RuleName, "dir=in", "action=allow",
            "protocol=UDP", "localport=" + port, "remoteip=" + vtep, "program=" + Environment.ProcessPath, "profile=any");
        if (code != 0) throw new InvalidOperationException(T("Nie udało się dodać reguły zapory: ", "Could not add the firewall rule: ") + text);
    }

    public static void RemoveFirewallRule() => Run("netsh.exe", "advfirewall", "firewall", "delete", "rule", "name=" + RuleName);

    /// <summary>
    /// WireGuard opens its port on behalf of our process. Without a rule made in advance Windows shows a firewall prompt and, once that is
    /// closed, saves a rule blocking the whole program, which beats every allow rule. The VXLAN port stays outside
    /// this rule, because it has its own, narrower one. WireGuard does not accept foreign packets without the key anyway.
    /// </summary>
    public static void AddWireGuardFirewallRule()
    {
        RemoveWireGuardFirewallRule();
        var (code, text) = Run("netsh.exe", "advfirewall", "firewall", "add", "rule", "name=" + WireGuardRuleName, "dir=in", "action=allow",
            "protocol=UDP", $"localport=1024-{Vxlan.DefaultPort - 1},{Vxlan.DefaultPort + 1}-65535", "program=" + Environment.ProcessPath, "profile=any");
        if (code != 0) throw new InvalidOperationException(T("Nie udało się dodać reguły zapory: ", "Could not add the firewall rule: ") + text);
    }

    public static void RemoveWireGuardFirewallRule() => Run("netsh.exe", "advfirewall", "firewall", "delete", "rule", "name=" + WireGuardRuleName);

    /// <summary>Whether the firewall has an enabled rule blocking inbound UDP to this program.</summary>
    public static bool IsBlockedByFirewall()
    {
        using Microsoft.Win32.RegistryKey? k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules");
        return k != null && k.GetValueNames().Any(n => k.GetValue(n) is string r && IsBlockRule(r, Environment.ProcessPath!));
    }

    public static bool IsBlockRule(string rule, string program)
    {
        string[] p = rule.Split('|');
        bool Has(string s) => p.Contains(s, StringComparer.OrdinalIgnoreCase);
        return Has("Action=Block") && Has("Active=TRUE") && Has("Dir=In") && (Has("Protocol=17") || !p.Any(x => x.StartsWith("Protocol=", StringComparison.OrdinalIgnoreCase)))
            && p.Any(x => x.StartsWith("App=", StringComparison.OrdinalIgnoreCase)
                       && Environment.ExpandEnvironmentVariables(x[4..]).Equals(program, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Removes only the rules found by IsBlockedByFirewall. Allow rules and blocks added by hand for TCP stay.
    /// Through COM, because netsh cannot select rules by whether they block.
    /// </summary>
    public static void RemoveBlock()
    {
        dynamic rules = ((dynamic)Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", true)!)!).Rules;
        var blocks = new List<dynamic>();
        foreach (dynamic r in rules)
            if (IsBlockRule((int)r.Action, (bool)r.Enabled, (int)r.Direction, (int)r.Protocol, r.ApplicationName as string, Environment.ProcessPath!)) blocks.Add(r);
        foreach (dynamic r in blocks)
        {
            // The firewall removes only by name, and names repeat, also among allow rules. So first give the rule a name unique in the system.
            string name = "WG-Frog " + Guid.NewGuid();
            r.Name = name;
            rules.Remove(name);
        }
        if (IsBlockedByFirewall()) throw new InvalidOperationException(T("Windows nie pozwolił usunąć blokady. Sprawdź reguły przychodzące w Zaporze Windows.", "Windows did not allow the block to be removed. Check the inbound rules in Windows Firewall."));
    }

    /// <summary>The same as above in firewall numbers: 0 = block, 1 = inbound, 17 = UDP, 256 = any protocol.</summary>
    internal static bool IsBlockRule(int action, bool enabled, int direction, int protocol, string? file, string program) =>
        action == 0 && enabled && direction == 1 && (protocol is 17 or 256) && file != null && Environment.ExpandEnvironmentVariables(file).Equals(program, StringComparison.OrdinalIgnoreCase);

    /// <summary>A system program without a window; full path, so as not to pick a planted file from the current folder.</summary>
    public static (int Code, string Text) Run(string file, params string[] arguments)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, file), arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using Process p = Process.Start(psi)!;
        Task<string> result = p.StandardOutput.ReadToEndAsync(), errors = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(60_000) || !Task.WaitAll([result, errors], 5000))
        {
            try { p.Kill(); } catch (InvalidOperationException) { }
            return (-1, T($"{file} nie odpowiada", $"{file} is not responding"));
        }
        return (p.ExitCode, (result.Result + errors.Result).Trim());
    }
}
