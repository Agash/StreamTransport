using Agash.StreamTransport.Media;
using Agash.StreamTransport.Threading;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.Streams;

/// <summary>What a send stream sends: the negotiated format and how fast it starts.</summary>
/// <param name="Format">The negotiated codec format.</param>
/// <param name="StartBitsPerSecond">The rate to start at.</param>
/// <param name="Alpha">How the frames' transparency travels, as negotiated.</param>
internal sealed record VideoSendSetup(
    VideoCodecFormat Format,
    long StartBitsPerSecond,
    AlphaLayout Alpha = AlphaLayout.None
);
