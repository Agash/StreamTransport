using System.ComponentModel;
using System.Net.NetworkInformation;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Net;

/// <summary>
/// The system's announcements that an interface or an address came or went. They are taken from the system itself, as
/// <see cref="NetworkChange"/> misses some on each: on Windows an address that is not preferred, on Linux every IPv6
/// address, and on macOS an address the system's own configuration did not set.
/// </summary>
internal static class AddressChanges
{
    /// <summary>Listens until the result is disposed.</summary>
    /// <param name="changed">Called after each change, one call at a time.</param>
    /// <param name="logger">The logging.</param>
    /// <returns>What ends it.</returns>
    /// <exception cref="Win32Exception">The system refuses.</exception>
    public static IDisposable Listen(Action changed, ILogger logger) =>
        OperatingSystem.IsWindows()
            ? new WindowsAddressChanges(changed)
            : new UnixAddressChanges(changed, logger);
}
