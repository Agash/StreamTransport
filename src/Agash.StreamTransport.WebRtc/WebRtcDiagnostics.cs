using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net.Sockets;
using Agash.StreamTransport.WebRtc.Ice;

namespace Agash.StreamTransport.WebRtc;

/// <summary>
/// The names the WebRTC stack reports metrics and traces under. Nothing is recorded or emitted until
/// something listens: add them to an OpenTelemetry provider, or watch the meter with
/// <c>dotnet-counters</c>. DTLS reports on Dtls.Core's own meter.
/// </summary>
public static class WebRtcDiagnostics
{
    /// <summary>The meter's name: <c>Agash.StreamTransport.WebRtc</c>.</summary>
    public const string MeterName = "Agash.StreamTransport.WebRtc";

    /// <summary>The activity source's name: <c>Agash.StreamTransport.WebRtc</c>.</summary>
    public const string ActivitySourceName = "Agash.StreamTransport.WebRtc";

    internal static ActivitySource ActivitySource { get; } =
        new(ActivitySourceName, typeof(WebRtcDiagnostics).Assembly.GetName().Version?.ToString());
}
