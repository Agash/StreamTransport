using Agash.StreamTransport.Conversion;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Native;
using static Agash.StreamTransport.Windows.Native.D3D12_RESOURCE_STATES;
using static Agash.StreamTransport.Windows.Native.DXGI_FORMAT;

namespace Agash.StreamTransport.Windows.Direct3D12;

/// <summary>Turns RGB textures into NV12 ones and back, on an engine.</summary>
/// <param name="engine">The engine.</param>
/// <param name="output">What is made.</param>
/// <param name="processing">How.</param>
internal sealed class D3D12Conversion(
    D3D12Engine engine,
    VideoStreamDescription output,
    VideoProcessing processing
) : IDisposable
{
    private D3D12TexturePool? _readable;

    /// <summary>The DXGI format of a pixel format.</summary>
    /// <param name="format">The pixel format.</param>
    /// <returns>The DXGI format.</returns>
    public static DXGI_FORMAT FormatOf(PixelFormat format) =>
        format switch
        {
            PixelFormat.Nv12 => DXGI_FORMAT_NV12,
            PixelFormat.Bgra => DXGI_FORMAT_B8G8R8A8_UNORM,
            PixelFormat.Rgba => DXGI_FORMAT_R8G8B8A8_UNORM,
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, message: null),
        };

    /// <summary>Submits an RGB frame's conversion to NV12, with its alpha packed beside or below it when asked.</summary>
    /// <param name="frame">The frame, on the engine's device.</param>
    /// <param name="image">Its texture.</param>
    /// <param name="into">The texture written.</param>
    /// <returns>The fence value the picture is finished at, and its colour.</returns>
    public (ulong Done, VideoColor Colour) ToYuv(
        in VideoFrame frame,
        D3D12Image image,
        PooledTexture into
    )
    {
        VideoColor colour = processing.Color ?? VideoColor.Bt709;
        var parameters = RgbToYuvParameters.For(
            output.Size,
            processing.Alpha,
            colour,
            frame.Format.VisibleRect
        );
        ComPtr<ID3D12Resource> source = D3D12Engine.TextureOf(image);
        DXGI_FORMAT format = ReadableAs(source);

        D3D12Pass pass = engine.Begin(D3D12Shader.RgbToYuv);
        pass.Read(0, source, format, (uint)image.Subresource);
        pass.Read(1, default, DXGI_FORMAT_R8_UNORM);
        (int width, int height) = (output.Size.Width / 2, output.Size.Height / 2);
        if (into.Luma.IsNull)
        {
            // The NV12 texture itself, plane by plane: no second pass.
            pass.Write(0, into.Texture, DXGI_FORMAT_R8_UNORM, plane: 0);
            pass.Write(1, into.Texture, DXGI_FORMAT_R8G8_UNORM, plane: 1);
            pass.Commands.Transition(
                into.Texture,
                D3D12_RESOURCE_STATE_COMMON,
                D3D12_RESOURCE_STATE_UNORDERED_ACCESS
            );
            pass.Run(parameters, width, height);
            pass.Commands.Transition(
                into.Texture,
                D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
                D3D12_RESOURCE_STATE_COMMON
            );
        }
        else
        {
            pass.Write(0, into.Luma, DXGI_FORMAT_R8_UNORM);
            pass.Write(1, into.Chroma, DXGI_FORMAT_R8G8_UNORM);
            pass.Run(parameters, width, height);
            CopyPlanes(pass.Commands, into);
        }

        return (engine.Submit(), colour);
    }

    /// <summary>
    /// Submits an NV12 frame's conversion to RGB, with its alpha taken from beside or below it when it is packed.
    /// </summary>
    /// <param name="frame">The frame, on the engine's device.</param>
    /// <param name="image">Its texture.</param>
    /// <param name="into">The texture written.</param>
    /// <returns>The fence value the picture is finished at, and its colour.</returns>
    public (ulong Done, VideoColor Colour) ToRgb(
        in VideoFrame frame,
        D3D12Image image,
        ComPtr<ID3D12Resource> into
    )
    {
        var parameters = YuvToRgbParameters.For(
            output.Size,
            processing.Alpha,
            frame.Color,
            frame.Format.VisibleRect
        );
        D3D12Pass pass = engine.Begin(D3D12Shader.YuvToRgb);
        (ComPtr<ID3D12Resource> planes, uint slice) = Readable(pass.Commands, image);
        pass.Read(0, planes, DXGI_FORMAT_R8_UNORM, slice, plane: 0);
        pass.Read(1, planes, DXGI_FORMAT_R8G8_UNORM, slice, plane: 1);
        pass.Write(0, into, FormatOf(output.PixelFormat));
        pass.Write(1, default, DXGI_FORMAT_R8_UNORM);
        pass.Commands.Transition(
            into,
            D3D12_RESOURCE_STATE_COMMON,
            D3D12_RESOURCE_STATE_UNORDERED_ACCESS
        );
        pass.Run(parameters, output.Size.Width, output.Size.Height);
        pass.Commands.Transition(
            into,
            D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
            D3D12_RESOURCE_STATE_COMMON
        );
        return (engine.Submit(), VideoColor.Srgb);
    }

    public void Dispose() => _readable?.Dispose();

    // The planes the shader wrote, into the NV12 texture they belong to.
    private static void CopyPlanes(D3D12Recording commands, PooledTexture into)
    {
        foreach (
            ComPtr<ID3D12Resource> plane in (ReadOnlySpan<ComPtr<ID3D12Resource>>)
                [into.Luma, into.Chroma]
        )
        {
            commands.Transition(
                plane,
                D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
                D3D12_RESOURCE_STATE_COPY_SOURCE
            );
        }

        commands.Transition(
            into.Texture,
            D3D12_RESOURCE_STATE_COMMON,
            D3D12_RESOURCE_STATE_COPY_DEST
        );
        commands.Copy(into.Texture, 0, into.Luma, 0);
        commands.Copy(into.Texture, 1, into.Chroma, 0);
        commands.Transition(
            into.Texture,
            D3D12_RESOURCE_STATE_COPY_DEST,
            D3D12_RESOURCE_STATE_COMMON
        );
        foreach (
            ComPtr<ID3D12Resource> plane in (ReadOnlySpan<ComPtr<ID3D12Resource>>)
                [into.Luma, into.Chroma]
        )
        {
            commands.Transition(
                plane,
                D3D12_RESOURCE_STATE_COPY_SOURCE,
                D3D12_RESOURCE_STATE_UNORDERED_ACCESS
            );
        }
    }

    // The format a shader reads an RGB texture in; a typeless texture is read as UNORM.
    private static DXGI_FORMAT ReadableAs(ComPtr<ID3D12Resource> texture)
    {
        DXGI_FORMAT actual = D3D12Memory.Describe(texture).Format;
        return actual switch
        {
            DXGI_FORMAT_B8G8R8A8_UNORM
            or DXGI_FORMAT_R8G8B8A8_UNORM
            or DXGI_FORMAT_B8G8R8X8_UNORM => actual,
            DXGI_FORMAT_B8G8R8A8_TYPELESS => DXGI_FORMAT_B8G8R8A8_UNORM,
            DXGI_FORMAT_R8G8B8A8_TYPELESS => DXGI_FORMAT_R8G8B8A8_UNORM,
            _ => throw new NotSupportedException($"{actual} cannot be read as 8-bit UNORM RGB."),
        };
    }

    // Decoder surfaces may deny shader access; those are copied into a readable NV12 texture first.
    private (ComPtr<ID3D12Resource> Planes, uint Slice) Readable(
        D3D12Recording commands,
        D3D12Image image
    )
    {
        ComPtr<ID3D12Resource> source = D3D12Engine.TextureOf(image);
        D3D12_RESOURCE_DESC description = D3D12Memory.Describe(source);
        if (
            !description.Flags.HasFlag(
                D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_DENY_SHADER_RESOURCE
            )
        )
        {
            return (source, (uint)image.Subresource);
        }

        VideoSize size = new((int)description.Width, (int)description.Height);
        if (_readable?.Fits(DXGI_FORMAT_NV12, size) != true)
        {
            _readable?.Dispose();
            _readable = new D3D12TexturePool(engine, DXGI_FORMAT_NV12, size.Width, size.Height);
        }

        PooledTexture copy = _readable.Rent();
        commands.Transition(
            copy.Texture,
            D3D12_RESOURCE_STATE_COMMON,
            D3D12_RESOURCE_STATE_COPY_DEST
        );
        for (uint plane = 0; plane < 2; plane++)
        {
            commands.Copy(
                copy.Texture,
                plane,
                source,
                (uint)image.Subresource + (plane * description.DepthOrArraySize)
            );
        }

        commands.Transition(
            copy.Texture,
            D3D12_RESOURCE_STATE_COPY_DEST,
            D3D12_RESOURCE_STATE_COMMON
        );

        // The copy is reused only by later work on this queue, which runs after this.
        copy.Release();
        return (copy.Texture, 0);
    }
}
