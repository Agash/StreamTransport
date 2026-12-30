using Agash.StreamTransport.Media;
using Agash.StreamTransport.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.Sync;

/// <summary>Something held for playout: an owned frame and where it goes.</summary>
internal interface IPlayoutEntry : IDisposable
{
    /// <summary>Hands the frame to its sink.</summary>
    void Play();
}
