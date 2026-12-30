using System.Globalization;
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>One way a video input can deliver frames: a pixel format, a size and a frame rate.</summary>
/// <param name="PixelFormat">The pixel format it sends.</param>
/// <param name="Size">The frame size.</param>
/// <param name="FrameRate">
/// Frames per second; null when the producer paces its frames and states no rate, as an application's
/// shared texture does.
/// </param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct VideoInputMode(
    PixelFormat PixelFormat,
    VideoSize Size,
    double? FrameRate
)
{
    /// <inheritdoc/>
    public override string ToString() =>
        FrameRate is { } rate
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{Size.Width}x{Size.Height} {PixelFormat} @ {rate:0.##}"
            )
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{Size.Width}x{Size.Height} {PixelFormat}, producer paced"
            );
}
