// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace FrogVXLAN.Siec;

public sealed record WpisTrasy(int Interfejs, IPNetwork Siec, IPAddress Brama);

/// <summary>Adresy, trasy i DNS karty WireGuard. Wszystko znika razem z karta.</summary>
public static unsafe partial class Trasy
{
    private const int RozmiarTrasy = 104, RozmiarAdresu = 80;
    private const int ERROR_NOT_FOUND = 1168, ERROR_OBJECT_ALREADY_EXISTS = 5010;

    [LibraryImport("iphlpapi.dll")] private static partial int GetIpForwardTable2(ushort rodzina, byte** tabela);
    [LibraryImport("iphlpapi.dll")] private static partial void FreeMibTable(void* tabela);
    [LibraryImport("iphlpapi.dll")] private static partial void InitializeIpForwardEntry(byte* w);
    [LibraryImport("iphlpapi.dll")] private static partial int CreateIpForwardEntry2(byte* w);
    [LibraryImport("iphlpapi.dll")] private static partial void InitializeUnicastIpAddressEntry(byte* w);
    [LibraryImport("iphlpapi.dll")] private static partial int CreateUnicastIpAddressEntry(byte* w);
    [LibraryImport("iphlpapi.dll")] private static partial int ConvertInterfaceLuidToIndex(ulong* luid, int* indeks);
    [LibraryImport("iphlpapi.dll")] private static partial int SetInterfaceDnsSettings(Guid karta, DNS_INTERFACE_SETTINGS* u);

    private struct DNS_INTERFACE_SETTINGS
    {
        public uint Version;
        public ulong Flags;
        public char* Domain, NameServer, SearchList;
        public uint RegistrationEnabled, RegisterAdapterName, EnableLLMNR, QueryAdapterName;
        public char* ProfileNameServer;
    }

    public static int Indeks(ulong luid)
    {
        int i;
        int blad = ConvertInterfaceLuidToIndex(&luid, &i);
        return blad == 0 ? i : throw new Win32Exception(blad);
    }

    public static List<WpisTrasy> Wszystkie()
    {
        var lista = new List<WpisTrasy>();
        byte* t;
        int blad = GetIpForwardTable2(0, &t);
        if (blad != 0) throw new Win32Exception(blad);
        try
        {
            int ile = *(int*)t;
            for (int i = 0; i < ile; i++)
            {
                byte* w = t + 8 + i * RozmiarTrasy;
                if (CzytajAdres(w + 12) is { } siec && CzytajAdres(w + 44) is { } brama)
                    lista.Add(new WpisTrasy(*(int*)(w + 8), Sieci.Utworz(siec, w[40]), brama));
            }
        }
        finally { FreeMibTable(t); }
        return lista;
    }

    public static void Dodaj(ulong luid, IPNetwork siec)
    {
        byte* w = stackalloc byte[RozmiarTrasy];
        InitializeIpForwardEntry(w);
        *(ulong*)w = luid;
        ZapiszAdres(w + 12, siec.BaseAddress, 0);
        w[40] = (byte)siec.PrefixLength;
        *(ushort*)(w + 44) = (ushort)siec.BaseAddress.AddressFamily;   // brama zerowa = prosto do karty
        *(int*)(w + 84) = 0;
        Ponawiaj(() => CreateIpForwardEntry2(w), T($"trasa {siec}", $"route {siec}"));
    }

    public static void DodajAdres(ulong luid, IPAddress adres, int prefiks)
    {
        byte* w = stackalloc byte[RozmiarAdresu];
        InitializeUnicastIpAddressEntry(w);
        ZapiszAdres(w, adres, 0);
        *(ulong*)(w + 32) = luid;
        w[60] = (byte)prefiks;
        *(int*)(w + 64) = 4;   // od razu gotowy, bez szukania duplikatow
        Ponawiaj(() => CreateUnicastIpAddressEntry(w), T($"adres {adres}/{prefiks}", $"address {adres}/{prefiks}"));
    }

    private static void Ponawiaj(Func<int> praca, string co)
    {
        // Przez chwile po zalozeniu karty stos IP jeszcze jej nie zna.
        for (int proba = 0; ; proba++)
        {
            int blad = praca();
            if (blad is 0 or ERROR_OBJECT_ALREADY_EXISTS) return;
            if (blad != ERROR_NOT_FOUND || proba == 40) throw new InvalidOperationException(T($"Windows nie przyjął: {co} ({new Win32Exception(blad).Message})", $"Windows did not accept: {co} ({new Win32Exception(blad).Message})"));
            Thread.Sleep(100);
        }
    }

    /// <summary>Puste listy czyszcza ustawienia, ktore Windows pamieta dla karty o tym identyfikatorze.</summary>
    public static void UstawDns(Guid karta, IEnumerable<IPAddress> serwery, IEnumerable<string> domeny)
    {
        IPAddress[] wszystkie = [.. serwery];
        foreach (AddressFamily r in new[] { AddressFamily.InterNetwork, AddressFamily.InterNetworkV6 })
        {
            string s = string.Join(",", wszystkie.Where(a => a.AddressFamily == r)), d = string.Join(",", domeny);
            fixed (char* ps = s, pd = d)
            {
                DNS_INTERFACE_SETTINGS u = new()
                {
                    Version = 1,
                    Flags = 0x2 | 0x4 | 0x8 | (r == AddressFamily.InterNetworkV6 ? 1u : 0),   // serwery, domeny, rejestracja (wylaczona)
                    NameServer = ps,
                    SearchList = pd,
                };
                int blad = SetInterfaceDnsSettings(karta, &u);
                if (blad != 0 && (s.Length > 0 || d.Length > 0)) throw new InvalidOperationException(T("Windows nie przyjął serwerów DNS: ", "Windows did not accept the DNS servers: ") + new Win32Exception(blad).Message);
            }
        }
    }

    /// <summary>SOCKADDR_INET: rodzina, port, adres.</summary>
    public static void ZapiszAdres(byte* p, IPAddress a, int port)
    {
        new Span<byte>(p, 28).Clear();
        *(ushort*)p = (ushort)a.AddressFamily;
        p[2] = (byte)(port >> 8);
        p[3] = (byte)port;
        int gdzie = a.AddressFamily == AddressFamily.InterNetwork ? 4 : 8;
        a.TryWriteBytes(new Span<byte>(p + gdzie, 28 - gdzie), out _);
    }

    public static IPAddress? CzytajAdres(byte* p) => (AddressFamily)(*(ushort*)p) switch
    {
        AddressFamily.InterNetwork => new IPAddress(new ReadOnlySpan<byte>(p + 4, 4)),
        AddressFamily.InterNetworkV6 => new IPAddress(new ReadOnlySpan<byte>(p + 8, 16)),
        _ => null,
    };
}
