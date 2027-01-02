using System.Globalization;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>
/// The picture a webcam shows, of one size and format for as long as it is open: each frame in the middle, with black
/// around it where it does not reach the edge.
/// </summary>
internal sealed class WebcamPicture
{
    private readonly byte[] _pixels;
    private VideoSize _shown;

    /// <summary>Initializes a new instance of the <see cref="WebcamPicture"/> class: a black picture.</summary>
    /// <param name="format">The format.</param>
    /// <param name="size">The size, in even numbers.</param>
    public WebcamPicture(PixelFormat format, VideoSize size)
    {
        Format = format;
        Size = size;
        _pixels = new byte[PlaneLayout.PackedSize(format, size)];
        BlackPicture.Fill(_pixels, format, size);
    }

    /// <summary>Gets the format.</summary>
    public PixelFormat Format { get; }

    /// <summary>Gets the size.</summary>
    public VideoSize Size { get; }

    /// <summary>Gets the picture, its planes back to back and its rows without padding.</summary>
    public ReadOnlySpan<byte> Pixels => _pixels;

    /// <summary>Draws a frame.</summary>
    /// <param name="frame">A frame in memory, in the picture's format and no larger than it.</param>
    /// <exception cref="ArgumentException">It is of another format, or larger.</exception>
    public void Draw(in VideoFrame frame)
    {
        VideoSize size = new(frame.Format.VisibleRect.Width, frame.Format.VisibleRect.Height);
        if (
            frame.Storage.Kind != VideoStorageKind.Cpu
            || frame.Format.PixelFormat != Format
            || size.Width > Size.Width
            || size.Height > Size.Height
        )
        {
            throw new ArgumentException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The webcam takes {Format} in memory, at most {Size.Width}x{Size.Height}; a processor makes that. The frame is {frame.Format.PixelFormat} {frame.Storage.Kind}, {size.Width}x{size.Height}."
                ),
                nameof(frame)
            );
        }

        if (size != _shown)
        {
            // What the last frame covered and this one does not.
            BlackPicture.Fill(_pixels, Format, Size);
            _shown = size;
        }

        // At even numbers, where 4:2:0 chroma starts a block and 4:2:2 a pair.
        VideoRect place = new(
            ((Size.Width - size.Width) / 2) & ~1,
            ((Size.Height - size.Height) / 2) & ~1,
            size.Width,
            size.Height
        );
        var packed = PlaneLayout.Packed(Format, Size);
        Span<VideoPlane> planes = stackalloc VideoPlane[packed.Count];
        for (int plane = 0; plane < planes.Length; plane++)
        {
            (int left, int top) = PlaneLayout.Origin(Format, plane, place);
            planes[plane] = packed[plane] with
            {
                Offset = packed[plane].Offset + (top * packed[plane].Stride) + left,
            };
        }

        frame.CopyVisibleTo(_pixels, new PlaneLayout(planes));
    }
}
