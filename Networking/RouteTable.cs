// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace FrogVXLAN.Networking;

public sealed record RouteEntry(int Interface, IPNetwork Network, IPAddress Gateway);

/// <summary>Addresses, routes and DNS of the WireGuard adapter. Everything disappears together with the adapter.</summary>
public static unsafe partial class RouteTable
{
    private const int RouteSize = 104, AddressSize = 80;
    private const int ERROR_NOT_FOUND = 1168, ERROR_OBJECT_ALREADY_EXISTS = 5010;

    [LibraryImport("iphlpapi.dll")] private static partial int GetIpForwardTable2(ushort family, byte** table);
    [LibraryImport("iphlpapi.dll")] private static partial void FreeMibTable(void* table);
    [LibraryImport("iphlpapi.dll")] private static partial void InitializeIpForwardEntry(byte* w);
    [LibraryImport("iphlpapi.dll")] private static partial int CreateIpForwardEntry2(byte* w);
    [LibraryImport("iphlpapi.dll")] private static partial void InitializeUnicastIpAddressEntry(byte* w);
    [LibraryImport("iphlpapi.dll")] private static partial int CreateUnicastIpAddressEntry(byte* w);
    [LibraryImport("iphlpapi.dll")] private static partial int ConvertInterfaceLuidToIndex(ulong* luid, int* index);
    [LibraryImport("iphlpapi.dll")] private static partial int SetInterfaceDnsSettings(Guid adapter, DNS_INTERFACE_SETTINGS* u);

    private struct DNS_INTERFACE_SETTINGS
    {
        public uint Version;
        public ulong Flags;
        public char* Domain, NameServer, SearchList;
        public uint RegistrationEnabled, RegisterAdapterName, EnableLLMNR, QueryAdapterName;
        public char* ProfileNameServer;
    }

    public static int AdapterIndex(ulong luid)
    {
        int i;
        int error = ConvertInterfaceLuidToIndex(&luid, &i);
        return error == 0 ? i : throw new Win32Exception(error);
    }

    public static List<RouteEntry> ReadAll()
    {
        var list = new List<RouteEntry>();
        byte* t;
        int error = GetIpForwardTable2(0, &t);
        if (error != 0) throw new Win32Exception(error);
        try
        {
            int count = *(int*)t;
            for (int i = 0; i < count; i++)
            {
                byte* w = t + 8 + i * RouteSize;
                if (ReadAddress(w + 12) is { } network && ReadAddress(w + 44) is { } gateway)
                    list.Add(new RouteEntry(*(int*)(w + 8), IpNetworks.Create(network, w[40]), gateway));
            }
        }
        finally { FreeMibTable(t); }
        return list;
    }

    public static void Add(ulong luid, IPNetwork network)
    {
        byte* w = stackalloc byte[RouteSize];
        InitializeIpForwardEntry(w);
        *(ulong*)w = luid;
        WriteAddress(w + 12, network.BaseAddress, 0);
        w[40] = (byte)network.PrefixLength;
        *(ushort*)(w + 44) = (ushort)network.BaseAddress.AddressFamily;   // zero gateway = directly to the adapter
        *(int*)(w + 84) = 0;
        Retry(() => CreateIpForwardEntry2(w), T($"trasa {network}", $"route {network}"));
    }

    public static void AddAddress(ulong luid, IPAddress address, int prefix)
    {
        byte* w = stackalloc byte[AddressSize];
        InitializeUnicastIpAddressEntry(w);
        WriteAddress(w, address, 0);
        *(ulong*)(w + 32) = luid;
        w[60] = (byte)prefix;
        *(int*)(w + 64) = 4;   // ready at once, without duplicate address detection
        Retry(() => CreateUnicastIpAddressEntry(w), T($"adres {address}/{prefix}", $"address {address}/{prefix}"));
    }

    private static void Retry(Func<int> work, string what)
    {
        // For a moment after the adapter is created the IP stack does not know it yet.
        for (int attempt = 0; ; attempt++)
        {
            int error = work();
            if (error is 0 or ERROR_OBJECT_ALREADY_EXISTS) return;
            if (error != ERROR_NOT_FOUND || attempt == 40) throw new InvalidOperationException(T($"Windows nie przyjął: {what} ({new Win32Exception(error).Message})", $"Windows did not accept: {what} ({new Win32Exception(error).Message})"));
            Thread.Sleep(100);
        }
    }

    /// <summary>Empty lists clear the settings Windows remembers for an adapter with this id.</summary>
    public static void SetDns(Guid adapter, IEnumerable<IPAddress> servers, IEnumerable<string> domains)
    {
        IPAddress[] all = [.. servers];
        foreach (AddressFamily r in new[] { AddressFamily.InterNetwork, AddressFamily.InterNetworkV6 })
        {
            string s = string.Join(",", all.Where(a => a.AddressFamily == r)), d = string.Join(",", domains);
            fixed (char* ps = s, pd = d)
            {
                DNS_INTERFACE_SETTINGS u = new()
                {
                    Version = 1,
                    Flags = 0x2 | 0x4 | 0x8 | (r == AddressFamily.InterNetworkV6 ? 1u : 0),   // servers, domains, registration (disabled)
                    NameServer = ps,
                    SearchList = pd,
                };
                int error = SetInterfaceDnsSettings(adapter, &u);
                if (error != 0 && (s.Length > 0 || d.Length > 0)) throw new InvalidOperationException(T("Windows nie przyjął serwerów DNS: ", "Windows did not accept the DNS servers: ") + new Win32Exception(error).Message);
            }
        }
    }

    /// <summary>SOCKADDR_INET: family, port, address.</summary>
    public static void WriteAddress(byte* p, IPAddress a, int port)
    {
        new Span<byte>(p, 28).Clear();
        *(ushort*)p = (ushort)a.AddressFamily;
        p[2] = (byte)(port >> 8);
        p[3] = (byte)port;
        int where = a.AddressFamily == AddressFamily.InterNetwork ? 4 : 8;
        a.TryWriteBytes(new Span<byte>(p + where, 28 - where), out _);
    }

    public static IPAddress? ReadAddress(byte* p) => (AddressFamily)(*(ushort*)p) switch
    {
        AddressFamily.InterNetwork => new IPAddress(new ReadOnlySpan<byte>(p + 4, 4)),
        AddressFamily.InterNetworkV6 => new IPAddress(new ReadOnlySpan<byte>(p + 8, 16)),
        _ => null,
    };
}
