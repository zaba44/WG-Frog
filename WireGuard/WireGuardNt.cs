// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FrogVXLAN.Networking;

namespace FrogVXLAN.WireGuard;

public sealed record PeerStatus(string Key, long Sent, long Received, DateTime? Handshake, IPEndPoint? Endpoint, List<IPNetwork> AllowedIPs, int Keepalive);

/// <summary>
/// A thin wrapper around wireguard.dll (documented API only). It does not open adapters of other programs and does not touch
/// the driver, because it is shared with the WireGuard app.
/// </summary>
public sealed unsafe class WireGuardNt : IDisposable
{
    public const int DriverVersion = 0x00010001;   // 1.1, together with the files in the "sterownik" folder

    // Structure layout from wireguard.h (8-byte alignment, the same on x86, x64 and arm64)
    public const int InterfaceSize = 80, PeerSize = 136, AllowedIpSize = 24;
    private const int ERROR_MORE_DATA = 234;

    /// <summary>
    /// WireGuard starts a handshake only when it has something to send, so a tunnel without PersistentKeepalive would stay silent and nobody would know whether it works.
    /// Until the first handshake it therefore sends empty packets every this many seconds (the first one at once); then WireGuardTunnel turns that off.
    /// </summary>
    public const int WakeKeepalive = 25;

    private static readonly Lock LoadLock = new();
    private static nint _dll;
    private static delegate* unmanaged[Stdcall]<char*, char*, Guid*, nint> _create;
    private static delegate* unmanaged[Stdcall]<nint, void> _close;
    private static delegate* unmanaged[Stdcall]<nint, ulong*, void> _luid;
    private static delegate* unmanaged[Stdcall]<nint, void*, uint, int> _setConfig;
    private static delegate* unmanaged[Stdcall]<nint, void*, uint*, int> _getConfig;
    private static delegate* unmanaged[Stdcall]<nint, int, int> _state;
    private static delegate* unmanaged[Stdcall]<uint> _version;
    private static volatile string _lastMessage = "";

    private readonly Lock _syncRoot = new();
    private nint _adapter;

    public ulong Luid { get; }

    public static string FilePath => Path.Combine(AppContext.BaseDirectory, "sterownik", "wireguard", RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "x86",
        _ => "amd64",
    }, "wireguard.dll");

    private static void Load()
    {
        lock (LoadLock)
        {
            if (_dll != 0) return;
            if (!File.Exists(FilePath)) throw new InvalidOperationException(T($"Brakuje pliku {FilePath}. Folder „sterownik” musi leżeć obok programu.", $"The file {FilePath} is missing. The “sterownik” folder must be next to the program."));
            nint d = NativeLibrary.Load(FilePath);
            _create = (delegate* unmanaged[Stdcall]<char*, char*, Guid*, nint>)NativeLibrary.GetExport(d, "WireGuardCreateAdapter");
            _close = (delegate* unmanaged[Stdcall]<nint, void>)NativeLibrary.GetExport(d, "WireGuardCloseAdapter");
            _luid = (delegate* unmanaged[Stdcall]<nint, ulong*, void>)NativeLibrary.GetExport(d, "WireGuardGetAdapterLUID");
            _setConfig = (delegate* unmanaged[Stdcall]<nint, void*, uint, int>)NativeLibrary.GetExport(d, "WireGuardSetConfiguration");
            _getConfig = (delegate* unmanaged[Stdcall]<nint, void*, uint*, int>)NativeLibrary.GetExport(d, "WireGuardGetConfiguration");
            _state = (delegate* unmanaged[Stdcall]<nint, int, int>)NativeLibrary.GetExport(d, "WireGuardSetAdapterState");
            _version = (delegate* unmanaged[Stdcall]<uint>)NativeLibrary.GetExport(d, "WireGuardGetRunningDriverVersion");
            var logger = (delegate* unmanaged[Stdcall]<delegate* unmanaged[Stdcall]<int, ulong, char*, void>, void>)NativeLibrary.GetExport(d, "WireGuardSetLogger");
            logger(&OnLogMessage);
            _dll = d;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnLogMessage(int level, ulong timeout, char* text)
    {
        try { if (level > 0) _lastMessage = new string(text); }
        catch { /* an exception must not escape into the library's code */ }
    }

    /// <summary>The version of the driver now loaded in Windows (0x00010001 = 1.1), or 0 when there is none.</summary>
    public static int RunningVersion()
    {
        Load();
        return (int)_version();
    }

    private static Exception Failure(string what, int code)
    {
        string k = _lastMessage;
        return new InvalidOperationException(T($"{what}: {new Win32Exception(code).Message} (kod {code}){(k.Length > 0 ? ". WireGuard: " + k : "")}", $"{what}: {new Win32Exception(code).Message} (code {code}){(k.Length > 0 ? ". WireGuard: " + k : "")}"));
    }

    public WireGuardNt(string name, Guid id)
    {
        Load();
        fixed (char* n = name, t = "WireGuard")
            _adapter = _create(n, t, &id);
        if (_adapter == 0) throw Failure(T("Nie udało się założyć karty WireGuard", "Could not create the WireGuard adapter"), Marshal.GetLastSystemError());
        ulong luid;
        _luid(_adapter, &luid);
        Luid = luid;
    }

    public void Enable()
    {
        int result;
        lock (_syncRoot) result = _state(RequireOpen(), 1);
        if (result == 0) throw Failure(T("Nie udało się włączyć karty WireGuard", "Could not turn on the WireGuard adapter"), Marshal.GetLastSystemError());
    }

    public void Configure(WireGuardConfig k, IReadOnlyList<IPEndPoint?> addresses)
    {
        int size = InterfaceSize + k.Peers.Sum(w => PeerSize + w.AllowedIPs.Count * AllowedIpSize);
        byte* b = AllocateBuffer(size);
        try
        {
            *(int*)b = 2 | 4 | 8;   // private key, port, replace all peers
            *(ushort*)(b + 4) = (ushort)k.ListenPort;
            k.PrivateKey.CopyTo(new Span<byte>(b + 6, 32));
            *(int*)(b + 72) = k.Peers.Count;
            byte* p = b + InterfaceSize;
            for (int i = 0; i < k.Peers.Count; i++)
            {
                Peer w = k.Peers[i];
                int flags = 1 | 4 | 32;   // public key, keepalive, replace AllowedIPs
                w.PublicKey.CopyTo(new Span<byte>(p + 8, 32));
                if (w.PresharedKey != null)
                {
                    flags |= 2;
                    w.PresharedKey.CopyTo(new Span<byte>(p + 40, 32));
                }
                *(ushort*)(p + 72) = (ushort)(w.Keepalive == 0 && addresses[i] != null ? WakeKeepalive : w.Keepalive);
                if (addresses[i] is { } e)
                {
                    flags |= 8;
                    RouteTable.WriteAddress(p + 76, e.Address, e.Port);
                }
                *(int*)p = flags;
                *(int*)(p + 128) = w.AllowedIPs.Count;
                p += PeerSize;
                foreach (IPNetwork s in w.AllowedIPs)
                {
                    s.BaseAddress.TryWriteBytes(new Span<byte>(p, 16), out _);
                    *(ushort*)(p + 16) = (ushort)s.BaseAddress.AddressFamily;
                    p[18] = (byte)s.PrefixLength;
                    p += AllowedIpSize;
                }
            }
            Send(b, size);
        }
        finally { Release(b, size); }
    }

    /// <summary>A new server address for an existing peer (a changing IP behind a DNS name).</summary>
    public void SetEndpoint(byte[] key, IPEndPoint e)
    {
        const int size = InterfaceSize + PeerSize;
        byte* b = AllocateBuffer(size);
        try
        {
            *(int*)(b + 72) = 1;
            byte* p = b + InterfaceSize;
            *(int*)p = 1 | 8 | 128;   // public key, endpoint, existing only
            key.CopyTo(new Span<byte>(p + 8, 32));
            RouteTable.WriteAddress(p + 76, e.Address, e.Port);
            Send(b, size);
        }
        finally { Release(b, size); }
    }

    /// <summary>How often, in seconds, to send an empty packet to the peer, 0 = never.</summary>
    public void SetKeepalive(byte[] key, int seconds)
    {
        const int size = InterfaceSize + PeerSize;
        byte* b = AllocateBuffer(size);
        try
        {
            *(int*)(b + 72) = 1;
            byte* p = b + InterfaceSize;
            *(int*)p = 1 | 4 | 128;   // public key, keepalive, existing only
            key.CopyTo(new Span<byte>(p + 8, 32));
            *(ushort*)(p + 72) = (ushort)seconds;
            Send(b, size);
        }
        finally { Release(b, size); }
    }

    private void Send(byte* b, int size)
    {
        int result;
        lock (_syncRoot) result = _setConfig(RequireOpen(), b, (uint)size);
        if (result == 0) throw Failure(T("WireGuard nie przyjął konfiguracji", "WireGuard did not accept the configuration"), Marshal.GetLastSystemError());
    }

    public (string PublicKey, int Port, List<PeerStatus> Peers) ReadPeers()
    {
        for (uint size = 4096; ;)
        {
            int occupied = (int)size;
            byte* b = AllocateBuffer(occupied);
            try
            {
                int result, error;
                lock (_syncRoot)
                {
                    result = _getConfig(RequireOpen(), b, &size);
                    error = Marshal.GetLastSystemError();
                }
                if (result == 0)
                {
                    if (error == ERROR_MORE_DATA) continue;
                    throw Failure(T("Nie udało się odczytać stanu WireGuard", "Could not read the WireGuard state"), error);
                }
                var peers = new List<PeerStatus>();
                byte* p = b + InterfaceSize;
                for (int i = *(int*)(b + 72); i > 0; i--)
                {
                    string key = Convert.ToBase64String(new ReadOnlySpan<byte>(p + 8, 32));
                    IPEndPoint? e = RouteTable.ReadAddress(p + 76) is { } a ? new IPEndPoint(a, p[78] << 8 | p[79]) : null;
                    long timeout = *(long*)(p + 120);
                    var networks = new List<IPNetwork>();
                    byte* s = p + PeerSize;
                    for (int j = *(int*)(p + 128); j > 0; j--, s += AllowedIpSize)
                        networks.Add(new IPNetwork(new IPAddress(new ReadOnlySpan<byte>(s, *(ushort*)(s + 16) == (ushort)AddressFamily.InterNetwork ? 4 : 16)), s[18]));
                    peers.Add(new PeerStatus(key, *(long*)(p + 104), *(long*)(p + 112), timeout == 0 ? null : DateTime.FromFileTimeUtc(timeout), e, networks, *(ushort*)(p + 72)));
                    p = s;
                }
                return (Convert.ToBase64String(new ReadOnlySpan<byte>(b + 38, 32)), *(ushort*)(b + 4), peers);
            }
            finally { Release(b, occupied); }
        }
    }

    private nint RequireOpen() => _adapter != 0 ? _adapter : throw new InvalidOperationException(T("Karta WireGuard jest już zamknięta.", "The WireGuard adapter is already closed."));

    private static byte* AllocateBuffer(int size)
    {
        byte* b = (byte*)NativeMemory.AlignedAlloc((nuint)size, 8);
        new Span<byte>(b, size).Clear();
        return b;
    }

    private static void Release(byte* b, int size)
    {
        new Span<byte>(b, size).Clear();   // it held the private key
        NativeMemory.AlignedFree(b);
    }

    public void Dispose()
    {
        lock (_syncRoot)
        {
            if (_adapter == 0) return;
            _close(_adapter);
            _adapter = 0;
        }
    }
}
