using System.Diagnostics.Metrics;

namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>
/// The meter the FFmpeg codecs report on. Nothing is recorded until something listens: add
/// <see cref="MeterName"/> to an OpenTelemetry provider or watch it with <c>dotnet-counters</c>.
/// </summary>
public static class FFmpegCodecDiagnostics
{
    /// <summary>The meter's name: <c>Agash.StreamTransport.Codecs.FFmpeg</c>.</summary>
    public const string MeterName = "Agash.StreamTransport.Codecs.FFmpeg";
}
