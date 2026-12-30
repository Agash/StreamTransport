using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net.Sockets;
using Agash.StreamTransport.WebRtc.Ice;

namespace Agash.StreamTransport.WebRtc;

/// <summary>
/// One span and one measurement of connecting: from starting ICE to the secure transport being up, or to what ended
/// it.
/// </summary>
/// <param name="time">The clock.</param>
/// <param name="metrics">The metrics.</param>
/// <param name="ice">The path.</param>
internal sealed class ConnectAttempt(TimeProvider time, WebRtcMetrics metrics, IceSession ice)
{
    [SuppressMessage(
        "Usage",
        "CA2213",
        Justification = "Settling stops it, which the first of connecting, failing and closing does."
    )]
    private Activity? _activity;
    private long _startedAt;
    private int _settled;

    /// <summary>Starts the span.</summary>
    /// <param name="role">This side's ICE role.</param>
    public void Start(IceRole role)
    {
        _startedAt = time.GetTimestamp();
        _activity = WebRtcDiagnostics.ActivitySource.StartActivity(
            "streamtransport.webrtc.connect"
        );
        _ = _activity?.SetTag(
            "streamtransport.webrtc.ice.role",
            role == IceRole.Controlling ? "controlling" : "controlled"
        );
    }

    /// <summary>Records how it ended, the first time.</summary>
    /// <param name="outcome">The outcome.</param>
    /// <param name="failure">What failed.</param>
    public void Settle(string outcome, Exception? failure = null)
    {
        if (_startedAt == 0 || Interlocked.Exchange(ref _settled, 1) != 0)
        {
            return;
        }

        metrics.ConnectDuration.Record(
            time.GetElapsedTime(_startedAt).TotalSeconds,
            WebRtcMetrics.Outcome(outcome)
        );
        if (_activity is not { } activity)
        {
            return;
        }

        _ = activity.SetTag("streamtransport.outcome", outcome);
        if (ice.SelectedPath is { } path)
        {
            _ = activity
                .SetTag("streamtransport.webrtc.ice.local_kind", WebRtcMetrics.Name(path.LocalKind))
                .SetTag(
                    "streamtransport.webrtc.ice.remote_kind",
                    WebRtcMetrics.Name(path.RemoteKind)
                )
                .SetTag(
                    "network.type",
                    path.Remote.AddressFamily == AddressFamily.InterNetworkV6 ? "ipv6" : "ipv4"
                );
        }

        if (failure is not null)
        {
            _ = activity.AddException(failure).SetStatus(ActivityStatusCode.Error, failure.Message);
        }

        activity.Stop();
    }
}
