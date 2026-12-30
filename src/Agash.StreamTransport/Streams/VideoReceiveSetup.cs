using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Sync;
using Agash.StreamTransport.Threading;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.Streams;

/// <summary>What a video receive stream is built from.</summary>
/// <param name="Format">The negotiated codec and its parameters.</param>
/// <param name="Alpha">How the sender laid out transparency.</param>
/// <param name="RequestKeyframe">Asks the sender for a keyframe; the transport combines requests.</param>
/// <param name="Transform">What frames pass through before the decoder; null for none.</param>
internal sealed record VideoReceiveSetup(
    VideoCodecFormat Format,
    AlphaLayout Alpha,
    Action RequestKeyframe,
    IEncodedVideoTransform? Transform = null
);
