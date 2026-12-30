using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using static Agash.StreamTransport.Linux.Libc;
using static Agash.StreamTransport.Linux.V4l2.V4l2Native;

namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>
/// Received video as a webcam: frames written to a v4l2loopback device, which video calls, browsers and
/// OBS open as a camera. The output is named by the device's path or card name.
/// </summary>
/// <param name="loggerFactory">Where outputs log.</param>
public sealed class V4l2VideoOutputProvider(ILoggerFactory? loggerFactory = null)
    : IVideoOutputProvider
{
    private readonly ILoggerFactory _loggers = loggerFactory ?? NullLoggerFactory.Instance;

    /// <inheritdoc/>
    public string Name => "v4l2";

    /// <inheritdoc/>
    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "Goes to the caller, which disposes it."
    )]
    public ValueTask<IVideoOutput> CreateAsync(string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        string path = Find(name)
            ?? throw new InvalidOperationException(
                $"There is no V4L2 output device '{name}'; load v4l2loopback to make one."
            );
        return ValueTask.FromResult<IVideoOutput>(new V4l2VideoOutput(Name, path, _loggers));
    }

    // A device that takes video out, by path or card name.
    private static string? Find(string name)
    {
        if (name.StartsWith("/dev/", StringComparison.Ordinal))
        {
            return name;
        }

        foreach (string path in Directory.EnumerateFiles("/dev", "video*"))
        {
            int fd = Open(path, ORdWr | ONonBlock | OCloExec);
            if (fd < 0)
            {
                continue;
            }

            try
            {
                Capability capability = default;
                if (
                    Control(fd, QueryCap, ref capability) == 0
                    && (capability.Effective & CapVideoOutput) != 0
                    && string.Equals(
                        capability.Card.ToString(),
                        name,
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                {
                    return path;
                }
            }
            finally
            {
                _ = Close(fd);
            }
        }

        return null;
    }
}
