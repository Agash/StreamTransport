using Agash.StreamTransport.Conversion;
using Agash.StreamTransport.Media;
using Metal;

namespace Agash.StreamTransport.MacOS.Metal;

/// <summary>One stream's conversions between BGRA and NV12, encoded into command buffers.</summary>
/// <param name="engine">The GPU.</param>
/// <param name="output">What is made.</param>
/// <param name="processing">What was asked.</param>
internal sealed class MetalConversion(
    MetalEngine engine,
    VideoStreamDescription output,
    VideoProcessing processing
)
{
    /// <summary>The colour of what is made.</summary>
    public VideoColor Colour { get; } =
        output.PixelFormat == PixelFormat.Nv12
            ? processing.Color ?? VideoColor.Bt709
            : VideoColor.Srgb;

    /// <summary>Encodes the conversion of a picture into the output's format.</summary>
    /// <param name="commands">The command buffer.</param>
    /// <param name="source">The surface it is on.</param>
    /// <param name="visible">The part of the surface that is the picture.</param>
    /// <param name="colour">Its colour.</param>
    /// <param name="into">The surface written.</param>
    public void Encode(
        IMTLCommandBuffer commands,
        IOSurface.IOSurface source,
        VideoRect visible,
        VideoColor colour,
        IOSurface.IOSurface into
    )
    {
        if (output.PixelFormat == PixelFormat.Nv12)
        {
            ToYuv(commands, source, visible, into);
        }
        else
        {
            ToRgb(commands, source, visible, colour, into);
        }
    }

    private static void Run<TParameters>(
        IMTLCommandBuffer commands,
        IMTLComputePipelineState kernel,
        TParameters parameters,
        MTLSize threads,
        params ReadOnlySpan<IMTLTexture> textures
    )
        where TParameters : unmanaged
    {
        using IMTLComputeCommandEncoder encoder = commands.ComputeCommandEncoder
            ?? throw new InvalidOperationException("The command buffer gave no compute encoder.");
        encoder.SetComputePipelineState(kernel);
        for (int i = 0; i < textures.Length; i++)
        {
            encoder.SetTexture(textures[i], (nuint)i);
        }

        encoder.SetBytes((nint)(&parameters), (nuint)sizeof(TParameters), 0);
        encoder.DispatchThreads(threads, new MTLSize(8, 8, 1));
        encoder.EndEncoding();
    }

    // BGRA to NV12, packing the alpha when asked.
    private void ToYuv(
        IMTLCommandBuffer commands,
        IOSurface.IOSurface source,
        VideoRect visible,
        IOSurface.IOSurface into
    )
    {
        VideoSize size = output.Size;
        using IMTLTexture rgb = engine.Texture(
            source,
            0,
            MTLPixelFormat.BGRA8Unorm,
            (int)source.Width,
            (int)source.Height,
            MTLTextureUsage.ShaderRead
        );
        using IMTLTexture luma = engine.Texture(
            into,
            0,
            MTLPixelFormat.R8Unorm,
            size.Width,
            size.Height,
            MTLTextureUsage.ShaderWrite
        );
        using IMTLTexture chroma = engine.Texture(
            into,
            1,
            MTLPixelFormat.RG8Unorm,
            size.Width / 2,
            size.Height / 2,
            MTLTextureUsage.ShaderWrite
        );
        Run(
            commands,
            engine.RgbToYuv,
            RgbToYuvParameters.For(size, processing.Alpha, Colour, visible),
            new MTLSize(size.Width / 2, size.Height / 2, 1),
            rgb,
            luma,
            chroma
        );
    }

    // NV12 to BGRA, unpacking the alpha when asked.
    private void ToRgb(
        IMTLCommandBuffer commands,
        IOSurface.IOSurface source,
        VideoRect visible,
        VideoColor colour,
        IOSurface.IOSurface into
    )
    {
        VideoSize size = output.Size;
        (int width, int height) = ((int)source.Width, (int)source.Height);
        using IMTLTexture luma = engine.Texture(
            source,
            0,
            MTLPixelFormat.R8Unorm,
            width,
            height,
            MTLTextureUsage.ShaderRead
        );
        using IMTLTexture chroma = engine.Texture(
            source,
            1,
            MTLPixelFormat.RG8Unorm,
            (width + 1) / 2,
            (height + 1) / 2,
            MTLTextureUsage.ShaderRead
        );
        using IMTLTexture rgb = engine.Texture(
            into,
            0,
            MTLPixelFormat.BGRA8Unorm,
            size.Width,
            size.Height,
            MTLTextureUsage.ShaderWrite
        );
        Run(
            commands,
            engine.YuvToRgb,
            YuvToRgbParameters.For(size, processing.Alpha, colour, visible),
            new MTLSize(size.Width, size.Height, 1),
            luma,
            chroma,
            rgb
        );
    }
}
