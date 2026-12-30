using System.Collections.Immutable;

namespace Agash.StreamTransport.Media;

/// <summary>What an audio encoder takes.</summary>
/// <param name="ImplementationName">Which implementation, for logs.</param>
/// <param name="Input">The PCM it takes as it is.</param>
public sealed record AudioEncoderInfo(string ImplementationName, AudioConstraints Input);
