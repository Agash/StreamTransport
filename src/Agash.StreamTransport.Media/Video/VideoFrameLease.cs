#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body. TODO(dotnet/roslyn#85842): not needed from Roslyn 5.13 on.
using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>
/// An owned frame. Disposing it releases the buffer (or signals the release point) exactly once;
/// using <see cref="Frame"/> afterwards throws <see cref="ObjectDisposedException"/>. A holder that reads
/// the frame on a GPU keeps the lease until that work has finished, since the producer may reuse the
/// surface as soon as the lease is released.
/// </summary>
/// <param name="storage">Where the pixels are.</param>
/// <param name="format">The pixel format and geometry.</param>
/// <param name="timestamp">When the frame was made.</param>
/// <param name="color">How samples map to colours.</param>
/// <param name="orientation">How to turn the buffer upright.</param>
/// <param name="duration">How long the frame is shown.</param>
[SuppressMessage(
    "Design",
    "CA1063",
    Justification = "A derived lease lets go of its buffer in Release, which runs once the last holder has gone."
)]
public abstract class VideoFrameLease(
    VideoStorage storage,
    VideoFormat format,
    MediaTimestamp timestamp,
    VideoColor color,
    VideoOrientation orientation,
    TimeSpan duration
) : IDisposable
{
    private int _disposed;

    // The holders of the frame: this lease and the shared leases made of it. The frame is released when
    // the last one goes.
    private int _holders = 1;

    // Made once: every read of Frame hands it out, and a pooled lease keeps it for its next frame.
    private Sharer? _sharer;

    /// <summary>Gets where the pixels are.</summary>
    public VideoStorage Storage { get; private set; } = storage;

    /// <summary>Gets the pixel format and geometry.</summary>
    public VideoFormat Format { get; private set; } = format;

    /// <summary>Gets when the frame was made.</summary>
    public MediaTimestamp Timestamp { get; private set; } = timestamp;

    /// <summary>Gets how samples map to colours.</summary>
    public VideoColor Color { get; private set; } = color;

    /// <summary>Gets how to turn the buffer upright.</summary>
    public VideoOrientation Orientation { get; private set; } = orientation;

    /// <summary>Gets how long the frame is shown.</summary>
    public TimeSpan Duration { get; private set; } = duration;

    /// <summary>Gets a value indicating whether the lease has been released.</summary>
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>Gets the frame, as a borrowed view that is valid while the lease is.</summary>
    /// <exception cref="ObjectDisposedException">The lease was released.</exception>
    public VideoFrame Frame
    {
        get
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            if (!Storage.TryGetValue(out CpuImage image))
            {
                return new VideoFrame(
                    Storage,
                    Format,
                    Timestamp,
                    default,
                    Color,
                    Orientation,
                    Duration,
                    KeepAgain
                );
            }

            PlaneLayout planes = image.Planes;
            return VideoFrame.FromPlanes(
                Format,
                Timestamp,
                GetPlane(0),
                planes[0].Stride,
                planes.Count > 1 ? GetPlane(1) : default,
                planes.Count > 1 ? planes[1].Stride : 0,
                planes.Count > 2 ? GetPlane(2) : default,
                planes.Count > 2 ? planes[2].Stride : 0,
                planes.Count > 3 ? GetPlane(3) : default,
                planes.Count > 3 ? planes[3].Stride : 0,
                Color,
                Orientation,
                Duration,
                KeepAgain
            );
        }
    }

    /// <summary>
    /// Gets how the frame is kept again when a consumer of <see cref="Frame"/> retains it. By default the lease
    /// is shared: the new lease holds this one's frame, released when every holder has let go. A producer
    /// with its own way of keeping frames (a pooled surface held again) overrides it.
    /// </summary>
    protected virtual IVideoFrameRetainer? KeepAgain => _sharer ??= new Sharer(this);

    /// <summary>
    /// Holds a plane of a CPU frame at its address, for a reader that takes pointers. The plane is read in place
    /// until the pin is disposed or the lease is, whichever comes first.
    /// </summary>
    /// <param name="index">Which plane.</param>
    /// <param name="pin">Its first byte, held there.</param>
    /// <returns>False when the producer's memory cannot be held at an address.</returns>
    /// <exception cref="ObjectDisposedException">The lease was released.</exception>
    public bool TryPinPlane(int index, out MemoryHandle pin)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        return TryPin(index, out pin);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            LetGo();
            GC.SuppressFinalize(this);
        }
    }

    /// <summary>The pin of a plane that never moves, being native memory: the lease alone keeps it.</summary>
    /// <param name="plane">The plane.</param>
    /// <returns>Its first byte.</returns>
    /// <safety>The plane is native memory, or an array allocated as pinned.</safety>
    protected static unsafe MemoryHandle PinNative(ReadOnlySpan<byte> plane) =>
        unsafe(new MemoryHandle(Unsafe.AsPointer(ref MemoryMarshal.GetReference(plane))));

    /// <summary>
    /// A plane of a CPU frame, from its first row, at the stride <see cref="Storage"/> gives; a lease
    /// on a CPU frame overrides it.
    /// </summary>
    /// <param name="index">Which plane.</param>
    /// <returns>The plane's bytes.</returns>
    protected virtual ReadOnlySpan<byte> GetPlane(int index) =>
        throw new NotSupportedException(
            $"This lease holds a {Storage.Kind} frame, which has no CPU planes."
        );

    /// <summary>
    /// Holds a plane at its address (<see cref="TryPinPlane"/>); a lease on a CPU frame overrides it when it can.
    /// </summary>
    /// <param name="index">Which plane.</param>
    /// <param name="pin">Its first byte, held there.</param>
    /// <returns>Whether it is held.</returns>
    protected virtual bool TryPin(int index, out MemoryHandle pin)
    {
        pin = default;
        return false;
    }

    /// <summary>
    /// Arms a released lease for another frame: it takes the frame's description and one holder again.
    /// For a producer that pools its leases, so keeping a frame allocates nothing; only that producer
    /// calls it, and only once the lease has been released. A lease is not used after its
    /// <see cref="Dispose"/>, as a pooled one is someone else's frame by then.
    /// </summary>
    /// <param name="frame">The frame the lease now holds.</param>
    protected void Reuse(in VideoFrame frame) => Reuse(in frame, frame.Storage);

    /// <summary>
    /// Arms a released lease for another frame held in storage of the lease's own (a copy of the
    /// frame's planes), as <see cref="Reuse(in VideoFrame)"/> does.
    /// </summary>
    /// <param name="frame">The frame the lease now holds a copy of.</param>
    /// <param name="storage">Where the copy is.</param>
    protected void Reuse(in VideoFrame frame, VideoStorage storage)
    {
        Storage = storage;
        Format = frame.Format;
        Timestamp = frame.Timestamp;
        Color = frame.Color;
        Orientation = frame.Orientation;
        Duration = frame.Duration;
        Volatile.Write(ref _holders, 1);
        Volatile.Write(ref _disposed, 0);
    }

    /// <summary>Releases the frame's buffer; called once.</summary>
    protected abstract void Release();

    private void LetGo()
    {
        if (Interlocked.Decrement(ref _holders) == 0)
        {
            Release();
        }
    }

    // Makes shared leases of a lease that is still held.
    private sealed class Sharer(VideoFrameLease owner) : IVideoFrameRetainer
    {
        public VideoFrameLease Retain(in VideoFrame frame)
        {
            int holders;
            do
            {
                holders = Volatile.Read(ref owner._holders);
                ObjectDisposedException.ThrowIf(holders == 0, owner);
            } while (
                Interlocked.CompareExchange(ref owner._holders, holders + 1, holders) != holders
            );

            return new SharedLease(owner);
        }
    }

    // Another holder of an owner's frame, reading it through the owner.
    private sealed class SharedLease(VideoFrameLease owner)
        : VideoFrameLease(
            owner.Storage,
            owner.Format,
            owner.Timestamp,
            owner.Color,
            owner.Orientation,
            owner.Duration
        )
    {
        protected override IVideoFrameRetainer? KeepAgain => new Sharer(owner);

        protected override ReadOnlySpan<byte> GetPlane(int index) => owner.GetPlane(index);

        protected override bool TryPin(int index, out MemoryHandle pin) =>
            owner.TryPin(index, out pin);

        protected override void Release() => owner.LetGo();
    }
}
