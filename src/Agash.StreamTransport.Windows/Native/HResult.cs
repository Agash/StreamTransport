using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Windows.Native;

/// <summary>What a COM method or a function reports.</summary>
/// <param name="Value">The code; negative for a failure.</param>
internal readonly record struct HResult(int Value)
{
    /// <summary>Gets a value indicating whether the call failed.</summary>
    public bool Failed => Value < 0;

    /// <summary>The exception that stands for a failure.</summary>
    /// <returns>The exception.</returns>
    public Exception ToException() =>
        // SAFETY: -1 stands for no error information; the thread's may be about an earlier call.
        unsafe(Marshal.GetExceptionForHR(Value, -1))
        ?? throw new InvalidOperationException($"0x{Value:X8} is no failure.");

    /// <summary>Throws the exception that stands for a failure.</summary>
    public void ThrowIfFailed()
    {
        if (Failed)
        {
            throw ToException();
        }
    }
}
