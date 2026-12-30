using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Spout;
using Microsoft.Extensions.Logging;
using Spout2.NET;

namespace Agash.StreamTransport.Windows;

/// <summary>Spout senders as inputs: OBS, VTube Studio, TouchDesigner and anything else sharing over Spout.</summary>
/// <param name="loggerFactory">Where inputs log.</param>
public sealed class SpoutVideoInputProvider(ILoggerFactory? loggerFactory = null)
    : IVideoInputProvider
{
    /// <inheritdoc/>
    public string Name => "spout";

    /// <inheritdoc/>
    public int Rank => 50;

    /// <inheritdoc/>
    public ValueTask<ImmutableArray<VideoInputInfo>> GetInputsAsync(
        CancellationToken cancellationToken
    ) =>
        ValueTask.FromResult<ImmutableArray<VideoInputInfo>>([
            .. SpoutSenders
                .GetAll()
                .Select(s => new VideoInputInfo(
                    Name,
                    s.Name,
                    s.Name,
                    MediaInputKind.Application,
                    Modes(s)
                )),
        ]);

    /// <inheritdoc/>
    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "Goes to the caller, which disposes it."
    )]
    public ValueTask<IVideoInput> OpenAsync(
        VideoInputInfo input,
        VideoInputRequest request,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(input);
        return ValueTask.FromResult<IVideoInput>(
            new VideoInput(
                new SpoutVideoSource(
                    new SpoutVideoSourceOptions { SenderName = input.Id },
                    loggerFactory
                ),
                input,
                input.Modes.IsDefaultOrEmpty ? null : input.Modes[0]
            )
        );
    }

    // A sender's texture as it stands, so a session knows the picture's size before the first frame (an
    // alpha packing is chosen by it). Spout states no frame rate (a sender counts frames, and the Spout SDK's
    // own rate is measured from that count), so the rate is the producer's, measured from its frames.
    private static ImmutableArray<VideoInputMode> Modes(SpoutSenderInfo sender) =>
        sender.Width > 0 && sender.Height > 0
            ?
            [
                new VideoInputMode(
                    sender.Format == SpoutFormat.Rgba8Unorm ? PixelFormat.Rgba : PixelFormat.Bgra,
                    new VideoSize(sender.Width, sender.Height),
                    FrameRate: null
                ),
            ]
            : [];
}
