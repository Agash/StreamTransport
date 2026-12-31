using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Agash.StreamTransport.Threading;

/// <summary>A Windows timer whose wake-up does not wait for the system tick.</summary>
[SupportedOSPlatform("windows")]
internal sealed partial class WaitableTimer : WaitHandle
{
    private const uint HighResolution = 2;
    private const uint AllAccess = 0x1F0003;

    private WaitableTimer(SafeWaitHandle handle) => SafeWaitHandle = handle;

    /// <summary>Creates a timer.</summary>
    /// <returns>The timer, or null on a Windows older than 10 1803, which has no such timers.</returns>
    public static WaitableTimer? TryCreate()
    {
        SafeWaitHandle handle = CreateTimer(0, 0, HighResolution, AllAccess);
        if (!handle.IsInvalid)
        {
            return new WaitableTimer(handle);
        }

        handle.Dispose();
        return null;
    }

    /// <summary>Lets the timer's waiter go once a time has passed.</summary>
    /// <param name="due">The time from now, more than zero.</param>
    public void Set(TimeSpan due)
    {
        // Negative is relative, in the 100 ns units TimeSpan counts in.
        long relative = -due.Ticks;
        _ = SetTimer(SafeWaitHandle, in relative, 0, 0, 0, resume: false);
    }

    /// <safety>No security attributes and no name are passed; the handle is owned by what is returned.</safety>
    [LibraryImport("kernel32", EntryPoint = "CreateWaitableTimerExW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static safe partial SafeWaitHandle CreateTimer(
        nint attributes,
        nint name,
        uint flags,
        uint access
    );

    /// <safety>The time is only read, and no completion routine is passed.</safety>
    [LibraryImport("kernel32", EntryPoint = "SetWaitableTimer")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static safe partial bool SetTimer(
        SafeWaitHandle timer,
        in long due,
        int period,
        nint completion,
        nint argument,
        [MarshalAs(UnmanagedType.Bool)] bool resume
    );
}
