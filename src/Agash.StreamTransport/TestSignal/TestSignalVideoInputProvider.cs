using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.TestSignal;

/// <summary>
/// The test signal's video as inputs of <c>test</c>: the plain signal, and <c>grain</c>, whose picture is as costly to
/// encode as a game's or a camera's and fills the rate it is given.
/// </summary>
/// <param name="generator">The signal; a shared one keeps video and audio aligned.</param>
/// <param name="loggerFactory">Where inputs log.</param>
public sealed class TestSignalVideoInputProvider(
    TestSignalGenerator generator,
    ILoggerFactory? loggerFactory = null
) : IVideoInputProvider
{
    private const string Grain = "grain";

    private static readonly ImmutableArray<VideoInputMode> _modes =
    [
        new(PixelFormat.Nv12, new VideoSize(1920, 1080), 60),
        new(PixelFormat.Nv12, new VideoSize(1920, 1080), 30),
        new(PixelFormat.Nv12, new VideoSize(1280, 720), 60),
        new(PixelFormat.Nv12, new VideoSize(1280, 720), 30),
        new(PixelFormat.Nv12, new VideoSize(640, 360), 30),
        // BGRA with alpha, as an avatar source sends: NV12 is cheaper to encode, so it is chosen unless
        // a request asks for BGRA.
        new(PixelFormat.Bgra, new VideoSize(1920, 1080), 60),
        new(PixelFormat.Bgra, new VideoSize(1920, 1080), 30),
        new(PixelFormat.Bgra, new VideoSize(1280, 720), 60),
        new(PixelFormat.Bgra, new VideoSize(1280, 720), 30),
        new(PixelFormat.Bgra, new VideoSize(640, 360), 30),
    ];

    /// <inheritdoc/>
    public string Name => "test";

    /// <inheritdoc/>
    public int Rank => 0;

    /// <inheritdoc/>
    public ValueTask<ImmutableArray<VideoInputInfo>> GetInputsAsync(
        CancellationToken cancellationToken
    ) =>
        ValueTask.FromResult<ImmutableArray<VideoInputInfo>>([
            new VideoInputInfo(Name, "signal", "Test signal", MediaInputKind.Generated, _modes),
            new VideoInputInfo(
                Name,
                Grain,
                "Test signal with grain",
                MediaInputKind.Generated,
                _modes
            ),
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
        ArgumentNullException.ThrowIfNull(request);
        // A generated picture has no native modes: the listed ones are what it offers by default, and a
        // size or rate asked for exactly is made as asked (an even size, as 4:2:0 needs).
        VideoInputMode mode = request.Choose(_modes) ?? _modes[3];
        if (request.Size is { Width: > 0, Height: > 0 } size)
        {
            mode = mode with { Size = new VideoSize(size.Width & ~1, size.Height & ~1) };
        }

        if (request.FrameRate is > 0 and var rate)
        {
            mode = mode with { FrameRate = rate };
        }

        return ValueTask.FromResult<IVideoInput>(
            new TestSignalVideoInput(
                generator,
                input,
                mode,
                string.Equals(input.Id, Grain, StringComparison.Ordinal),
                loggerFactory ?? NullLoggerFactory.Instance
            )
        );
    }
}
