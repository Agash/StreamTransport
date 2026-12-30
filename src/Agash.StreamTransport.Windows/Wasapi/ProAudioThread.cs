using Agash.StreamTransport.Windows.Native;

namespace Agash.StreamTransport.Windows.Wasapi;

/// <summary>
/// Has Windows schedule the calling thread as an audio thread until this is disposed, on the same thread.
/// Without the scheduler service the thread keeps its priority.
/// </summary>
internal readonly struct ProAudioThread : IDisposable
{
    private readonly nint _registration;

    private ProAudioThread(nint registration) => _registration = registration;

    /// <summary>Registers the calling thread.</summary>
    /// <returns>The registration.</returns>
    public static ProAudioThread Enter()
    {
        uint task = 0;
        fixed (char* name = "Pro Audio")
        {
            // SAFETY: both pointers are read and written during the call only.
            return new ProAudioThread(
                unsafe(NativeMethods.AvSetMmThreadCharacteristicsW(name, &task))
            );
        }
    }

    public void Dispose()
    {
        if (_registration != 0)
        {
            _ = NativeMethods.AvRevertMmThreadCharacteristics(_registration);
        }
    }
}
