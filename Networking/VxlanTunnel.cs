// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net;
using System.Net.Sockets;

namespace FrogVXLAN.Networking;

/// <summary>A layer 2 adapter as seen by the tunnel. TAP in the program, an in-memory fake in tests.</summary>
public interface IFrameAdapter : IDisposable
{
    /// <summary>Waits for a frame sent by Windows. Returns its length, or 0 after an interrupt.</summary>
    int Read(Span<byte> buffer);

    /// <summary>Passes a frame to Windows. Returns false when the adapter did not accept it.</summary>
    bool Write(ReadOnlySpan<byte> frame);

    /// <summary>Wakes the thread waiting in <see cref="Read"/>. After that the adapter can only be disposed.</summary>
    void Interrupt();
}

/// <summary>Which way to reach the VTEP. Index 0 = not bound to an interface (loopback tests).</summary>
public sealed record NetworkPath(IPAddress LocalAddress, int InterfaceIndex);

public sealed class TunnelCounters
{
    public long FramesSent, BytesSent, FramesReceived, BytesReceived;
    public long RejectedForeignAddress, RejectedForeignVni, RejectedDamaged, SendErrors, AdapterErrors;

    /// <summary>Environment.TickCount64 of the last valid frame from the other side, 0 = none yet.</summary>
    public long LastReceived;
}

/// <summary>
/// Moves frames between the adapter and a single fixed VTEP. Two threads: adapter -> network and network -> adapter.
/// The socket is bound to the interface that leads to the VTEP, so no route
/// received through the tunnel itself can turn its own packets back.
/// </summary>
public sealed class VxlanTunnel : IDisposable
{
    private const int IP_UNICAST_IF = 31;
    private const int SIO_UDP_CONNRESET = unchecked((int)0x9800000C);

    private readonly IFrameAdapter _adapter;
    private readonly IPAddress _vtep;
    private readonly SocketAddress _target;
    private readonly uint _vni;
    private readonly int _port;
    private readonly Thread _sendThread, _receiveThread;
    private volatile Socket? _socket;
    private volatile bool _stopping;

    public TunnelCounters Counters { get; } = new();

    public VxlanTunnel(IFrameAdapter adapter, IPEndPoint vtep, uint vni, int localPort)
    {
        if (vtep.AddressFamily != AddressFamily.InterNetwork) throw new ArgumentException(T("Na razie tylko adres IPv4.", "Only IPv4 addresses for now."));
        if (vni > Vxlan.MaxVni) throw new ArgumentOutOfRangeException(nameof(vni));
        _adapter = adapter;
        _vtep = vtep.Address;
        _target = vtep.Serialize();
        _vni = vni;
        _port = localPort;
        _sendThread = new Thread(SendLoop) { IsBackground = true, Name = "VXLAN nadawanie" };
        _receiveThread = new Thread(ReceiveLoop) { IsBackground = true, Name = "VXLAN odbior" };
    }

    public void Start(NetworkPath path)
    {
        SetPath(path);
        _sendThread.Start();
        _receiveThread.Start();
    }

    /// <summary>Opens a socket on the given path; null pauses the tunnel (nothing goes out and nothing comes in).</summary>
    public void SetPath(NetworkPath? path)
    {
        Socket? old = _socket;
        _socket = null;
        old?.Dispose();
        if (path == null || _stopping) return;

        var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            // Without this a single "port unreachable" from the router ends receiving with error 10054.
            s.IOControl(SIO_UDP_CONNRESET, [0, 0, 0, 0], null);
            s.ExclusiveAddressUse = true;
            s.ReceiveBufferSize = 4 << 20;
            s.SendBufferSize = 1 << 20;
            if (path.InterfaceIndex != 0)
                s.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)IP_UNICAST_IF, IPAddress.HostToNetworkOrder(path.InterfaceIndex));
            s.Bind(new IPEndPoint(path.LocalAddress, _port));
        }
        catch
        {
            s.Dispose();
            throw;
        }
        _socket = s;
    }

    private void SendLoop()
    {
        // The header is always the same, so it stays in the buffer permanently and the frame goes right behind it.
        byte[] buffer = new byte[Vxlan.HeaderLength + 2048];
        Vxlan.WriteHeader(buffer, _vni);
        while (!_stopping)
        {
            int n = _adapter.Read(buffer.AsSpan(Vxlan.HeaderLength));
            if (n == 0) return;
            if (n < Vxlan.MinFrame) continue;
            Socket? s = _socket;
            if (s == null) continue;
            try
            {
                s.SendTo(buffer.AsSpan(0, Vxlan.HeaderLength + n), SocketFlags.None, _target);
                Interlocked.Increment(ref Counters.FramesSent);
                Interlocked.Add(ref Counters.BytesSent, n);
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                Interlocked.Increment(ref Counters.SendErrors);
            }
        }
    }

    private void ReceiveLoop()
    {
        byte[] buffer = new byte[65536];
        var sender = new SocketAddress(AddressFamily.InterNetwork);
        byte[] expected = _vtep.GetAddressBytes();
        while (!_stopping)
        {
            Socket? s = _socket;
            if (s == null) { Thread.Sleep(50); continue; }
            int n;
            try
            {
                n = s.ReceiveFrom(buffer, SocketFlags.None, sender);
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                // A closed socket means a path change or the end; after any other error pause briefly, so as not to spin the loop.
                if (!_stopping && ReferenceEquals(s, _socket)) Thread.Sleep(50);
                continue;
            }

            // Only the address is checked: the VXLAN source port varies by design (RFC 7348, section 5).
            if (!sender.Buffer.Span.Slice(4, 4).SequenceEqual(expected))
            {
                Interlocked.Increment(ref Counters.RejectedForeignAddress);
                continue;
            }
            switch (Vxlan.Unpack(buffer.AsSpan(0, n), _vni, out ReadOnlySpan<byte> frame))
            {
                case VxlanResult.Valid when frame.Length <= Vxlan.MaxFrame:
                    Interlocked.Increment(ref Counters.FramesReceived);
                    Interlocked.Add(ref Counters.BytesReceived, frame.Length);
                    Volatile.Write(ref Counters.LastReceived, Environment.TickCount64);
                    if (!_adapter.Write(frame)) Interlocked.Increment(ref Counters.AdapterErrors);
                    break;
                case VxlanResult.ForeignVni:
                    Interlocked.Increment(ref Counters.RejectedForeignVni);
                    break;
                default:
                    Interlocked.Increment(ref Counters.RejectedDamaged);
                    break;
            }
        }
    }

    /// <summary>Stops both threads and only then disposes the adapter.</summary>
    public void Dispose()
    {
        if (_stopping) return;
        _stopping = true;
        _adapter.Interrupt();
        _socket?.Dispose();
        _socket = null;
        if (_sendThread.IsAlive) _sendThread.Join();
        if (_receiveThread.IsAlive) _receiveThread.Join();
        _adapter.Dispose();
    }
}
