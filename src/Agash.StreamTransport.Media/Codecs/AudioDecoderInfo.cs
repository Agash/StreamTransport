using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>What an audio decoder produces.</summary>
/// <param name="ImplementationName">Which implementation, for logs.</param>
/// <param name="Output">The PCM it produces.</param>
public sealed record AudioDecoderInfo(string ImplementationName, AudioFormat Output);
