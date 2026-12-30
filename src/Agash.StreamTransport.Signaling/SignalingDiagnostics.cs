using System.Diagnostics.Metrics;

namespace Agash.StreamTransport.Signaling;

/// <summary>
/// The meter the signaling router reports on. Nothing is recorded until something listens: add
/// <see cref="MeterName"/> to an OpenTelemetry provider or watch it with <c>dotnet-counters</c>.
/// </summary>
public static class SignalingDiagnostics
{
    /// <summary>The meter's name: <c>Agash.StreamTransport.Signaling</c>.</summary>
    public const string MeterName = "Agash.StreamTransport.Signaling";
}
