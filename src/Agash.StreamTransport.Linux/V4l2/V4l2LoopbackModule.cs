using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>
/// Whether the v4l2loopback kernel module, which makes webcam devices that programs write to, is there. The kernel has a
/// directory in <c>/sys/module</c> for each loaded module, and <c>depmod</c> lists every installed one in
/// <c>modules.dep</c> beside the modules of that kernel release.
/// </summary>
/// <param name="root">The directory the system's files are under.</param>
/// <param name="logger">Where a list that cannot be read is reported.</param>
internal sealed partial class V4l2LoopbackModule(string root, ILogger logger)
{
    private const string Module = "v4l2loopback";

    /// <summary>What has to be done so that the module gives a device, when there is none.</summary>
    /// <returns>The reason there is no device.</returns>
    public VideoOutputReason ReasonForNoDevice()
    {
        if (Directory.Exists(Path.Combine(root, "sys", "module", Module)))
        {
            return VideoOutputReason.NoDevice;
        }

        return IsInstalled()
            ? VideoOutputReason.DriverNotLoaded
            : VideoOutputReason.DriverNotInstalled;
    }

    // A line is a module's file, a colon, and the files it needs. The file may be compressed: updates/v4l2loopback.ko.zst.
    private static bool IsTheModule(string line)
    {
        ReadOnlySpan<char> file = line;
        int colon = file.IndexOf(':');
        if (colon >= 0)
        {
            file = file[..colon];
        }

        return file[(file.LastIndexOf('/') + 1)..]
            .StartsWith($"{Module}.ko", StringComparison.Ordinal);
    }

    // Installed for the running kernel: a module built for another one cannot be loaded into it.
    private bool IsInstalled()
    {
        try
        {
            string release = File.ReadLines(
                    Path.Combine(root, "proc", "sys", "kernel", "osrelease")
                )
                .First();

            // NixOS keeps the modules of the kernel it booted in the second place.
            return new[]
            {
                Path.Combine(root, "lib", "modules", release, "modules.dep"),
                Path.Combine(
                    root,
                    "run",
                    "booted-system",
                    "kernel-modules",
                    "lib",
                    "modules",
                    release,
                    "modules.dep"
                ),
            }.Any(static list => File.Exists(list) && File.ReadLines(list).Any(IsTheModule));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogListUnreadable(exception);
            return false;
        }
    }

    [LoggerMessage(
        2572,
        LogLevel.Warning,
        "The list of kernel modules could not be read, so v4l2loopback counts as not installed."
    )]
    private partial void LogListUnreadable(Exception exception);
}
