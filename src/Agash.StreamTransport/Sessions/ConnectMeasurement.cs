using System.Diagnostics;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Sessions;

/// <summary>
/// One session's connect, from its start to media flowing or to the failure: one span and one measurement.
/// </summary>
/// <param name="role">The session's role.</param>
/// <param name="clock">The media clock.</param>
/// <param name="metrics">The library's instruments.</param>
internal sealed class ConnectMeasurement(
    MediaSessionRole role,
    MediaClock clock,
    StreamTransportMetrics metrics
) : IDisposable
{
    private Activity? _activity;
    private MediaTime _started;

    /// <summary>Starts the measurement.</summary>
    /// <param name="endpoints">What the session sends and receives.</param>
    public void Start(MediaEndpoints endpoints)
    {
        _started = clock.Now;
        _activity = StreamTransportDiagnostics.ActivitySource.StartActivity(
            "streamtransport.session.connect"
        );
        _activity?.SetTag(
            "streamtransport.session.role",
            role == MediaSessionRole.Offerer ? "offerer" : "answerer"
        );
        _activity?.SetTag("streamtransport.session.video", endpoints.HasVideo);
        _activity?.SetTag("streamtransport.session.audio", endpoints.HasAudio);
    }

    /// <summary>Records how the connect ended.</summary>
    /// <param name="connected">The connect, completed.</param>
    public void Settle(Task connected)
    {
        string outcome;
        if (connected.IsCompletedSuccessfully)
        {
            outcome = "connected";
        }
        else
        {
            outcome = connected.IsCanceled ? "canceled" : "failed";
        }

        metrics.SessionConnectDuration.Record(
            (clock.Now - _started).TotalSeconds,
            StreamTransportMetrics.Role(role),
            StreamTransportMetrics.Outcome(outcome)
        );
        if (_activity is not { } activity)
        {
            return;
        }

        activity.SetTag("streamtransport.outcome", outcome);
        if (connected.Exception?.InnerException is { } exception)
        {
            activity.AddException(exception);
            activity.SetStatus(ActivityStatusCode.Error, exception.Message);
        }

        activity.Stop();
    }

    /// <inheritdoc/>
    public void Dispose() => _activity?.Dispose();
}
