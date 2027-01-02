using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using static Agash.StreamTransport.Linux.V4l2.V4l2Native;

namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>
/// The video devices programs write to, above all those of the v4l2loopback module.
/// </summary>
/// <remarks>
/// <para>
/// A v4l2loopback device answers <c>VIDIOC_QUERYCAP</c> with the driver "v4l2 loopback". Loaded with <c>exclusive_caps=1</c>
/// it has the output capability only while nothing writes to it, and the capture capability only while something does.
/// Without that option it always has both, and its <c>state</c> attribute in sysfs reads "capture" while something writes;
/// versions before 0.13 have no such attribute, but there <c>format</c> is empty until something does.
/// </para>
/// <para>
/// A node that cannot be opened does not say what it is. The attribute <c>max_openers</c> in sysfs, which the module gives
/// its devices and everybody may read, does.
/// </para>
/// </remarks>
/// <param name="root">The directory the system's files are under.</param>
/// <param name="reader">Asks a node what it is.</param>
/// <param name="logger">Where nodes that are left out are reported.</param>
internal sealed partial class V4l2OutputDevices(string root, IV4l2NodeReader reader, ILogger logger)
{
    private const string LoopbackDriver = "v4l2 loopback";
    private const int ENotPermitted = 1;
    private const int EAccess = 13;
    private const int EBusy = 16;

    private readonly V4l2LoopbackModule _module = new(root, logger);

    /// <summary>What an error number of opening or setting up a device says to a user.</summary>
    /// <param name="error">The error number.</param>
    /// <returns>The reason.</returns>
    public static VideoOutputReason ReasonFor(int error) =>
        error switch
        {
            EAccess or ENotPermitted => VideoOutputReason.NoAccess,
            EBusy => VideoOutputReason.InUse,
            _ => VideoOutputReason.NoAnswer,
        };

    /// <summary>The devices, in the order of their numbers.</summary>
    /// <param name="provider">The name of the provider that lists them.</param>
    /// <param name="cancellationToken">Ends the enumeration.</param>
    /// <returns>The devices, those in use or out of reach included.</returns>
    public ImmutableArray<VideoOutputInfo> List(
        string provider,
        CancellationToken cancellationToken
    )
    {
        string directory = Path.Combine(root, "dev");
        if (!Directory.Exists(directory))
        {
            return [];
        }

        List<VideoOutputInfo> devices = [];
        foreach (
            string path in Directory
                .EnumerateFileSystemEntries(directory, "video*")
                .Order(V4l2NodeOrder.Instance)
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Describe(provider, path) is { } device)
            {
                devices.Add(device);
            }
        }

        return V4l2NodeNames.TellApart(
            [.. devices],
            static device => device.Name,
            static device => device with { Name = $"{device.Name} ({device.Id})" }
        );
    }

    /// <summary>Whether one of the devices can be written to, and what is missing when none can.</summary>
    /// <param name="devices">What <see cref="List"/> returned.</param>
    /// <returns>The state.</returns>
    public VideoOutputState StateOf(ImmutableArray<VideoOutputInfo> devices)
    {
        if (devices.IsEmpty)
        {
            return VideoOutputState.NeedsSetup(_module.ReasonForNoDevice());
        }

        if (devices.Any(static device => device.State.Readiness == VideoOutputReadiness.Ready))
        {
            return VideoOutputState.Ready;
        }

        // A device that only has to be given free is closer to working than one this user may not open.
        return VideoOutputState.NeedsSetup(
            devices.Any(static device => device.State.Reason == VideoOutputReason.InUse)
                ? VideoOutputReason.InUse
                : VideoOutputReason.NoAccess
        );
    }

    private VideoOutputInfo? Describe(string provider, string path)
    {
        string attributes = Path.Combine(
            root,
            "sys",
            "class",
            "video4linux",
            Path.GetFileName(path)
        );
        V4l2Node node = reader.Read(path);
        if (node.Error != 0)
        {
            // Nothing tells what another driver's node would take.
            if (!File.Exists(Path.Combine(attributes, "max_openers")))
            {
                LogUnopenable(path, node.Error);
                return null;
            }

            return new VideoOutputInfo(
                provider,
                path,
                Attribute(attributes, "name") is { Length: > 0 } label ? label : path,
                VideoOutputState.NeedsSetup(ReasonFor(node.Error))
            );
        }

        bool takesVideo = (node.Capabilities & CapVideoOutput) != 0;
        bool isLoopback = string.Equals(node.Driver, LoopbackDriver, StringComparison.Ordinal);
        if (!takesVideo && !isLoopback)
        {
            return null;
        }

        bool inUse = isLoopback && (!takesVideo || HasWriter(attributes));
        return new VideoOutputInfo(
            provider,
            path,
            node.Card,
            inUse ? VideoOutputState.NeedsSetup(VideoOutputReason.InUse) : VideoOutputState.Ready
        );
    }

    private bool HasWriter(string attributes) =>
        Attribute(attributes, "state") is { } state
            ? string.Equals(state, "capture", StringComparison.Ordinal)
            : Attribute(attributes, "format") is { Length: > 0 };

    // One value of a device in sysfs, or null when the driver has none of that name.
    private string? Attribute(string attributes, string name)
    {
        string path = Path.Combine(attributes, name);
        try
        {
            return File.Exists(path) ? File.ReadLines(path).FirstOrDefault(string.Empty) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogAttributeUnreadable(exception, path);
            return null;
        }
    }

    [LoggerMessage(2573, LogLevel.Debug, "{Path} could not be opened ({Errno}); it is not listed.")]
    private partial void LogUnopenable(string path, int errno);

    [LoggerMessage(2574, LogLevel.Debug, "{Path} could not be read.")]
    private partial void LogAttributeUnreadable(Exception exception, string path);
}
