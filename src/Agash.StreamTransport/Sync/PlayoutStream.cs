using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Sync;

/// <summary>Which of a session's streams a frame belongs to, for playout.</summary>
internal enum PlayoutStream
{
    Audio,
    Video,
}
