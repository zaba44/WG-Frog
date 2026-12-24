// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Processes;

namespace FrogVXLAN.Views;

internal enum TunnelEvent { None, Failed, Lost, Connected, Restored }

/// <summary>
/// When to notify about a tunnel. A problem is reported once: a loss after three seconds, and a tunnel that has never worked after half a minute,
/// because right after sign-in there is often no internet. A return is reported only after a reported problem. Called every second.
/// </summary>
internal sealed class TunnelWatcher
{
    internal const int FailuresToLost = 3, FailuresFromStart = 30;

    private bool _confirmed, _reported;
    private int _failures;

    /// <param name="watching">The user has the program window in front of them, so they can see that the tunnel did not come up.</param>
    public TunnelEvent Observe(TunnelView w, bool watching)
    {
        switch (w)
        {
            case TunnelView.Connected:
                TunnelEvent z = !_reported ? TunnelEvent.None : _confirmed ? TunnelEvent.Restored : TunnelEvent.Connected;
                (_confirmed, _reported, _failures) = (true, false, 0);
                return z;
            case TunnelView.Disconnected or TunnelView.Disconnecting:
                (_confirmed, _reported, _failures) = (false, false, 0);
                break;
            case TunnelView.Idle or TunnelView.VxlanOnly:
                _failures = 0;
                break;
            case TunnelView.NotResponding or TunnelView.Hung or TunnelView.Error when !_reported:
                if (++_failures < (_confirmed ? FailuresToLost : FailuresFromStart) || !_confirmed && watching) break;
                _reported = true;
                return _confirmed ? TunnelEvent.Lost : TunnelEvent.Failed;
        }
        return TunnelEvent.None;
    }
}
