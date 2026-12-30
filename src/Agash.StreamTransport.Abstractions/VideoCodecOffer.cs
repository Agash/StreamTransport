using System.Collections.Immutable;
using System.Net;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport;

/// <summary>A video codec as offered: its format and the ways it can carry alpha, most preferred first.</summary>
/// <param name="Format">The codec and its parameters.</param>
/// <param name="Alpha">The alpha layouts this side can send or take with it; empty for none.</param>
public sealed record VideoCodecOffer(VideoCodecFormat Format, ImmutableArray<AlphaLayout> Alpha);
