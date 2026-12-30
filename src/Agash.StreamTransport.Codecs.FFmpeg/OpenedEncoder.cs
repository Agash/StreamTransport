using Agash.StreamTransport.Media;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg;

/// <summary>An FFmpeg encoder and the rate it was opened at.</summary>
/// <param name="Encoder">The encoder.</param>
/// <param name="Rate">The rate.</param>
internal sealed record OpenedEncoder(FF.Encoder Encoder, RateTarget Rate);
