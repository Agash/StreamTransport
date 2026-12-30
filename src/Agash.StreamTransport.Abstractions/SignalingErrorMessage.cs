using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agash.StreamTransport;

/// <summary>A connection-level error from the router.</summary>
/// <param name="Code">The error code.</param>
/// <param name="Detail">A human-readable detail.</param>
public sealed record SignalingErrorMessage(SignalingErrorCode Code, string Detail)
    : SignalingMessage;
