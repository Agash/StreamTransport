using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Sync;
using Agash.StreamTransport.Threading;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.Streams;

/// <summary>Where a receive stream's timing frames go, and the clocks that place them.</summary>
/// <param name="SenderClockOffset">This side's clock less the sender's, when estimated.</param>
/// <param name="Reported">Takes each timing frame's report once the frame is presented.</param>
internal sealed record VideoTimingSetup(
    Func<TimeSpan?> SenderClockOffset,
    Action<VideoFrameTimingReport> Reported
);
