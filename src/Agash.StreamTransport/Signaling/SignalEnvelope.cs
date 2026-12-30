using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>JSON envelope for a signaling message on the wire.</summary>
internal sealed class SignalEnvelope
{
    public string Type { get; set; } = string.Empty;
    public string? Sdp { get; set; }
    public string? Candidate { get; set; }
    public string? SdpMid { get; set; }
    public int? SdpMLineIndex { get; set; }
}
