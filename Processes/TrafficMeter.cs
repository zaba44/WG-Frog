// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
namespace FrogVXLAN.Processes;

/// <summary>Speed and traffic history of the last minute, computed from the bytes reported every second by the tunnel process.</summary>
public sealed class TrafficMeter
{
    public const int Samples = 60;

    private readonly Queue<(double Download, double Upload)?> _samples = new();
    private TunnelStatus? _last;
    private long _lastTime;

    /// <summary>A gap in the measurement is null, not zero.</summary>
    public IReadOnlyCollection<(double Download, double Upload)?> History => _samples;
    public (double Download, double Upload) Now { get; private set; }

    /// <summary>When the bytes last grew (Environment.TickCount64), 0 = never.</summary>
    public long LastReceived { get; private set; }
    public long LastSent { get; private set; }

    public void Clear()
    {
        _samples.Clear();
        _last = null;
        Now = default;
        LastReceived = LastSent = 0;
    }

    public void Add(TunnelStatus? s, long now)
    {
        if (s == null || ReferenceEquals(s, _last))
        {
            // Two one-second clocks can miss each other, so a missing report becomes a gap only after a while.
            if (_last == null || now - _lastTime < 2500) return;
            Now = default;
            Push(null);
            return;
        }
        if (_last is { } p && s.Received >= p.Received && s.Sent >= p.Sent)
        {
            double t = Math.Max(0.2, (now - _lastTime) / 1000.0);
            if (s.Received > p.Received) LastReceived = now;
            if (s.Sent > p.Sent) LastSent = now;
            Now = ((s.Received - p.Received) / t, (s.Sent - p.Sent) / t);
            Push(Now);
        }
        else
        {
            if (s.Received > 0) LastReceived = now;
            if (s.Sent > 0) LastSent = now;
        }
        (_last, _lastTime) = (s, now);
    }

    private void Push((double, double)? p)
    {
        _samples.Enqueue(p);
        while (_samples.Count > Samples) _samples.Dequeue();
    }
}

/// <summary>What the user sees. NotResponding is about the server, Hung about our tunnel process.</summary>
public enum TunnelView { Disconnected, Connecting, Connected, Idle, NotResponding, Hung, Disconnecting, Error, VxlanOnly }

public static class TunnelAssessment
{
    /// <summary>WireGuard renews the handshake every 2 minutes while there is traffic. After 3 minutes a handshake no longer proves anything.</summary>
    public const int HandshakeValidSeconds = 180;

    /// <summary>How long we wait for the first reply before saying there is none.</summary>
    private const int ReplyTimeout = 15;

    /// <param name="reconnecting">The tunnel process died and is being started again.</param>
    /// <param name="handshake">Seconds since the last handshake, null = none yet.</param>
    /// <param name="sinceSent">Seconds since something was last sent, null = nothing.</param>
    /// <param name="silent">One of the servers does not reply to what we send (PeerLiveness).</param>
    public static TunnelView Assess(TunnelPhase f, bool reconnecting, bool hasWireGuard, long? handshake, long secondsSinceStart, long? sinceSent, bool silent) => f switch
    {
        TunnelPhase.Connecting => reconnecting ? TunnelView.Hung : TunnelView.Connecting,
        TunnelPhase.NotResponding => TunnelView.Hung,
        TunnelPhase.Disconnecting => TunnelView.Disconnecting,
        TunnelPhase.Error => TunnelView.Error,
        TunnelPhase.Connected when !hasWireGuard => TunnelView.VxlanOnly,
        TunnelPhase.Connected when silent => TunnelView.NotResponding,
        TunnelPhase.Connected when handshake < HandshakeValidSeconds => TunnelView.Connected,
        TunnelPhase.Connected when handshake == null && secondsSinceStart < ReplyTimeout => TunnelView.Connecting,
        TunnelPhase.Connected when handshake == null => sinceSent == null ? TunnelView.Idle : TunnelView.NotResponding,
        TunnelPhase.Connected => TunnelView.Idle,   // we are not sending anything, so it is unknown whether the server responds
        _ => TunnelView.Disconnected,
    };
}
