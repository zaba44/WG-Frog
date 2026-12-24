// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using FrogVXLAN.Networking;
using Xunit;

namespace FrogVXLAN.Tests;

/// <summary>An in-memory adapter: the test puts in frames "from Windows" and collects what the tunnel passed "to Windows".</summary>
internal sealed class FakeAdapter : IFrameAdapter
{
    private readonly BlockingCollection<byte[]> _fromWindows = [];
    public BlockingCollection<byte[]> ToWindows { get; } = [];
    public bool IsReleased { get; private set; }

    public void Send(byte[] frame) => _fromWindows.Add(frame);

    public int Read(Span<byte> buffer)
    {
        try
        {
            byte[] r = _fromWindows.Take();
            r.CopyTo(buffer);
            return r.Length;
        }
        catch (InvalidOperationException) { return 0; }
    }

    public bool Write(ReadOnlySpan<byte> frame) { ToWindows.Add(frame.ToArray()); return true; }
    public void Interrupt() => _fromWindows.CompleteAdding();
    public void Dispose() => IsReleased = true;
}

/// <summary>Real UDP on the loopback: 127.0.0.1 and 127.0.0.2 pretend to be two computers.</summary>
public class VxlanTunnelTests
{
    private static readonly IPAddress A = IPAddress.Parse("127.0.0.1"), B = IPAddress.Parse("127.0.0.2"), C = IPAddress.Parse("127.0.0.3");

    private static int _port = 24789;
    private static int FreePort() => Interlocked.Increment(ref _port);

    private static byte[] Frame(int length, byte pattern) => [.. Enumerable.Range(0, length).Select(i => (byte)(i + pattern))];

    private static (VxlanTunnel, FakeAdapter) Run(IPAddress mine, IPAddress second, int port, uint vni)
    {
        var adapter = new FakeAdapter();
        var t = new VxlanTunnel(adapter, new IPEndPoint(second, port), vni, port);
        t.Start(new NetworkPath(mine, 0));
        return (t, adapter);
    }

    private static void WaitFor(Func<bool> condition) => Assert.True(SpinWait.SpinUntil(condition, 3000), "Nie doczekano się wyniku.");

    [Fact]
    public void Two_instances_exchange_frames_both_ways()
    {
        int port = FreePort();
        var (ta, ka) = Run(A, B, port, 46);
        var (tb, kb) = Run(B, A, port, 46);
        using (ta) using (tb)
        {
            for (int i = 0; i < 200; i++)
            {
                byte[] r1 = Frame(i % 2 == 0 ? 42 : 1514, (byte)i), r2 = Frame(1384, (byte)(i * 3));
                ka.Send(r1);
                kb.Send(r2);
                Assert.True(kb.ToWindows.TryTake(out var u, 3000));
                Assert.Equal(r1, u);
                Assert.True(ka.ToWindows.TryTake(out u, 3000));
                Assert.Equal(r2, u);
            }
            WaitFor(() => ta.Counters.FramesSent == 200);
            Assert.Equal(200, ta.Counters.FramesReceived);
            Assert.Equal(200 * 1384, ta.Counters.BytesReceived);
        }
        Assert.True(ka.IsReleased && kb.IsReleased);
    }

    [Fact]
    public void Foreign_address_and_VNI_never_reach_the_adapter_but_any_source_port_does()
    {
        int port = FreePort();
        var (t, k) = Run(A, B, port, 46);
        using (t)
        {
            using var foreign = new UdpClient(new IPEndPoint(C, 0));
            using var vtep = new UdpClient(new IPEndPoint(B, 0));
            var target = new IPEndPoint(A, port);
            byte[] good = new byte[68], wrongVni = new byte[68];
            Vxlan.Pack(Frame(60, 1), 46, good);
            Vxlan.Pack(Frame(60, 1), 45, wrongVni);

            foreign.Send(good, target);
            WaitFor(() => t.Counters.RejectedForeignAddress == 1);
            vtep.Send(wrongVni, target);
            WaitFor(() => t.Counters.RejectedForeignVni == 1);
            vtep.Send(new byte[5], target);
            WaitFor(() => t.Counters.RejectedDamaged == 1);
            Assert.Empty(k.ToWindows);

            vtep.Send(good, target);
            Assert.True(k.ToWindows.TryTake(out var u, 3000));
            Assert.Equal(Frame(60, 1), u);
        }
    }

    [Fact]
    public void Receiving_survives_a_closed_port_on_the_other_side()
    {
        int port = FreePort();
        var (t, k) = Run(A, B, port, 46);
        using (t)
        {
            // Nobody listens on the other side, so Windows replies "port unreachable".
            for (int i = 0; i < 5; i++) k.Send(Frame(60, 0));
            WaitFor(() => t.Counters.FramesSent == 5);
            Thread.Sleep(100);
            var (t2, k2) = Run(B, A, port, 46);
            using (t2)
            {
                k2.Send(Frame(60, 7));
                Assert.True(k.ToWindows.TryTake(out var u, 3000));
                Assert.Equal(Frame(60, 7), u);
            }
        }
    }

    [Fact]
    public void Paused_tunnel_sends_nothing_and_works_after_resuming()
    {
        int port = FreePort();
        var (ta, ka) = Run(A, B, port, 46);
        var (tb, kb) = Run(B, A, port, 46);
        using (ta) using (tb)
        {
            ta.SetPath(null);
            ka.Send(Frame(60, 1));
            Assert.False(kb.ToWindows.TryTake(out _, 300));
            ta.SetPath(new NetworkPath(A, 0));
            ka.Send(Frame(60, 2));
            Assert.True(kb.ToWindows.TryTake(out var u, 3000));
            Assert.Equal(Frame(60, 2), u);
            kb.Send(Frame(60, 3));
            Assert.True(ka.ToWindows.TryTake(out u, 3000));
            Assert.Equal(Frame(60, 3), u);
        }
    }
}
