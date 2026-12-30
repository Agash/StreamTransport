using System.Collections.Immutable;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.WebRtc.Ice.Sockets;

namespace Agash.StreamTransport.WebRtc.Ice;

/// <summary>
/// ICE timing: check pacing (RFC 8445 appendix B.1), liveness, keep-alive cadence and consent (RFC 7675).
/// The defaults are libwebrtc's; a mobile profile shortens <see cref="ReceivingTimeout"/> so a dead path
/// is left sooner, and tests shorten everything to run failover without real-time waits.
/// </summary>
public sealed record IceTimings
{
    /// <summary>The production timing.</summary>
    public static IceTimings Default { get; } = new();

    /// <summary>The pacing between connectivity checks: one per interval. 50 ms.</summary>
    public TimeSpan Ta { get; init; } = TimeSpan.FromMilliseconds(50);

    /// <summary>The retransmission timeout of a connectivity check. 500 ms.</summary>
    public TimeSpan CheckRto { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// How long a pair may go without receiving anything, media or checks, before it counts as not
    /// receiving: the selected pair is then weak, every valid pair is pinged fast, and the agent moves to
    /// one that is receiving. 2.5 s.
    /// </summary>
    public TimeSpan ReceivingTimeout { get; init; } = TimeSpan.FromMilliseconds(2500);

    /// <summary>
    /// How often the selected pair, the one media goes on, is checked for consent: each period drawn from
    /// 0.8 to 1.2 times this (RFC 7675 section 5.1, which sets 5 s and forbids less than 4 s). Its liveness
    /// comes from the media and RTCP arriving on it; checks only renew consent. 5 s.
    /// </summary>
    public TimeSpan ConsentInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How often the other valid pairs, which carry no media, are checked while the selected pair is weak,
    /// so a failover finds them receiving. 900 ms.
    /// </summary>
    public TimeSpan WeakPingInterval { get; init; } = TimeSpan.FromMilliseconds(900);

    /// <summary>
    /// How often the valid pairs other than the selected one are pinged while the selected pair is strong,
    /// so a failover finds them warm. 5 s.
    /// </summary>
    public TimeSpan StandbyPingInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long two pairs' receiving states must have held before the agent switches to the one that is
    /// receiving over a higher-ranked one that is not, against flapping. 1 s.
    /// </summary>
    public TimeSpan SwitchingDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How long without a response to its checks before the selected pair loses consent. 30 s.</summary>
    public TimeSpan ConsentTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long checks run with no pair selected before the agent reports
    /// <see cref="IceConnectionState.Failed"/>, even once every pair has failed: RFC 8863's PAC timer, the
    /// time a peer's checks need to reveal a peer-reflexive candidate. 39.5 s, a check transaction with
    /// all its retransmissions.
    /// </summary>
    public TimeSpan FailureTimeout { get; init; } = TimeSpan.FromSeconds(39.5);
}
