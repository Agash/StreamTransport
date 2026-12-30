using System.Globalization;
using System.Runtime.InteropServices;
using static Agash.StreamTransport.Linux.Libc;

namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>An eventfd that ends a thread's wait for a device.</summary>
internal sealed class WakeEvent : IDisposable
{
    // EFD_CLOEXEC and EFD_NONBLOCK are the flags open(2) takes.
    private const int Flags = V4l2Native.OCloExec | V4l2Native.ONonBlock;

    private readonly int _fd = EventFd(0, Flags);

    /// <summary>Initializes a new instance of the <see cref="WakeEvent"/> class: an event that is not set.</summary>
    /// <exception cref="IOException">The process has no descriptor left.</exception>
    public WakeEvent()
    {
        if (_fd < 0)
        {
            throw new IOException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"An eventfd could not be made ({Marshal.GetLastPInvokeError()})."
                )
            );
        }
    }

    /// <summary>Ends the wait there is, or the next one.</summary>
    public void Set()
    {
        ulong one = 1;

        // SAFETY: an eventfd takes the eight bytes of the count.
        _ = unsafe(Write(_fd, &one, sizeof(ulong)));
    }

    /// <summary>Waits until a device has something to read or the event is set, and resets the event.</summary>
    /// <param name="device">The device's descriptor.</param>
    /// <returns>Whether the event was set.</returns>
    /// <exception cref="IOException">The wait failed.</exception>
    public bool Wait(int device)
    {
        Span<PollFd> waits =
        [
            new PollFd { Fd = device, Events = PollIn },
            new PollFd { Fd = _fd, Events = PollIn },
        ];
        fixed (PollFd* pointer = waits)
        {
            // SAFETY: the descriptors are pinned and as many as stated.
            while (unsafe(Poll(pointer, (nuint)waits.Length, -1)) < 0)
            {
                int errno = Marshal.GetLastPInvokeError();
                if (errno != EIntr)
                {
                    throw new IOException(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"The device could not be waited for ({errno})."
                        )
                    );
                }
            }
        }

        if ((waits[1].ReturnedEvents & PollIn) == 0)
        {
            return false;
        }

        Reset();
        return true;
    }

    /// <summary>Takes back a <see cref="Set"/> no wait has seen.</summary>
    public void Reset()
    {
        ulong count;

        // SAFETY: an eventfd gives the eight bytes of the count, or nothing when it is not set.
        _ = unsafe(Read(_fd, &count, sizeof(ulong)));
    }

    /// <summary>Closes it.</summary>
    public void Dispose() => _ = Close(_fd);
}
