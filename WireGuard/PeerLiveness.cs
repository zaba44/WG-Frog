// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
namespace FrogVXLAN.WireGuard;

/// <summary>
/// Detects a server that stopped responding, separately for each peer. A peer that receives data and has nothing to send back
/// normally answers with an empty packet after 10 s, and without any packet WireGuard starts a new handshake after 15 s. A longer silence means that nobody replies.
/// Empty packets (keepalive) alone need no reply, so without traffic nothing is known and nothing is reported.
/// </summary>
public sealed class PeerLiveness
{
    /// <summary>15 s to a new handshake, 5 s to its retry when the first packet was lost, and a moment for the reply.</summary>
    internal const long SilenceLimit = 22_000;

    /// <summary>After the computer wakes up, the network returns within a few seconds.</summary>
    internal const long WakeGrace = 15_000;
    private const long MaxTickGap = 5_000;

    /// <summary>The counter gives bytes only. An empty packet has 32, and one reading may contain two. Real data without a reply leads to a handshake of 148 after 15 s anyway.</summary>
    private const long MaxEmptyPacketBytes = 64;

    private sealed class PeerTrace
    {
        public long Sent, Received;
        public long? WaitingSince, NoRouteSince;
        public bool IsSilent;
    }

    private readonly Dictionary<string, PeerTrace> _traces = [];
    private long _lastTick, _graceUntil;

    /// <summary>Called every second.</summary>
    /// <param name="noRoute">Windows has no way to send a packet to the server, for example without internet. The counter stands still then, and there will be no reply.</param>
    public void Add(IEnumerable<PeerStatus> peers, long now, Func<PeerStatus, bool>? noRoute = null)
    {
        bool woken = _lastTick != 0 && now - _lastTick > MaxTickGap;
        _lastTick = now;
        if (woken) _graceUntil = now + WakeGrace;
        foreach (PeerStatus w in peers)
        {
            if (!_traces.TryGetValue(w.Key, out PeerTrace? s)) _traces[w.Key] = s = new PeerTrace();
            long sentNow = w.Sent - s.Sent, receivedNow = w.Received - s.Received;
            (s.Sent, s.Received) = (w.Sent, w.Received);
            if (receivedNow != 0 || sentNow < 0) (s.WaitingSince, s.NoRouteSince, s.IsSilent) = (null, null, false);   // a reply or a counter reset
            else if (!s.IsSilent && now < _graceUntil) s.WaitingSince = s.NoRouteSince = null;
            else if (!s.IsSilent)
            {
                if (sentNow > MaxEmptyPacketBytes) s.WaitingSince ??= now;
                s.NoRouteSince = noRoute?.Invoke(w) == true ? s.NoRouteSince ?? now : null;   // a short break without traffic means nothing
                if (s.WaitingSince is { } c && now - c >= SilenceLimit || s.NoRouteSince is { } b && now - b >= SilenceLimit) (s.IsSilent, s.WaitingSince) = (true, Math.Min(s.WaitingSince ?? long.MaxValue, s.NoRouteSince ?? long.MaxValue));
            }
        }
    }

    /// <summary>For how many seconds the peer has been silent. Null = it replies, or we send nothing to it.</summary>
    public long? SilentSeconds(string key) => _traces.TryGetValue(key, out PeerTrace? s) && s is { IsSilent: true, WaitingSince: { } c } ? (_lastTick - c) / 1000 : null;
}
