using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Direct3D12;
using static Agash.StreamTransport.Windows.Native.D3D12_RESOURCE_STATES;

namespace Agash.StreamTransport.Windows.Tests;

// A Direct3D 12 device on the default adapter, with what tests need to put pictures on it and read
// results back: textures in COMMON, as frames carry them.
internal sealed class TestGpu : IDisposable
{
    private readonly D3D12Engine _engine;
    private readonly List<ComPtr<ID3D12Resource>> _textures = [];

    private TestGpu(D3D12Engine engine) => _engine = engine;

    public GpuIdentity Adapter => _engine.Adapter;

    public ComPtr<ID3D12Device> Device => _engine.Device;

    public static TestGpu Open()
    {
        COMException missing;
        try
        {
            using ComPtr<ID3D12Device> device = D3D12Devices.Create(adapter: null);
            return new TestGpu(new D3D12Engine(device, direct: true));
        }
        catch (COMException exception)
        {
            missing = exception;
        }

        Assert.Inconclusive($"No Direct3D 12 device: 0x{missing.HResult:X8}.");
        throw missing;
    }

    // A texture holding the given planes, each tightly packed row by row, as a frame states it.
    public D3D12Image Upload(DXGI_FORMAT format, int width, int height, params byte[][] planes)
    {
        ComPtr<ID3D12Resource> texture = _engine.Memory.CreateTexture(
            format,
            width,
            height,
            unorderedAccess: false
        );
        _textures.Add(texture);
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT[] footprints = Footprints(
            texture,
            planes.Length,
            out ulong size
        );
        using ComPtr<ID3D12Resource> buffer = _engine.Memory.CreateUploadBuffer(size);
        Access(buffer, size, memory =>
        {
            for (int plane = 0; plane < planes.Length; plane++)
            {
                ReadOnlySpan<byte> rows = planes[plane];
                foreach (Range row in Rows(footprints[plane]))
                {
                    int length = memory[row].Length;
                    rows[..length].CopyTo(memory[row]);
                    rows = rows[length..];
                }
            }
        });

        D3D12Recording commands = _engine.Begin();
        commands.Transition(texture, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_DEST);
        for (int plane = 0; plane < planes.Length; plane++)
        {
            commands.CopyFromBuffer(texture, (uint)plane, buffer, footprints[plane]);
        }

        commands.Transition(texture, D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_COMMON);
        _engine.WaitFor(_engine.Submit());

        // SAFETY: the texture is kept until this is disposed.
        return unsafe(new D3D12Image(texture.Address, 0, Adapter));
    }

    // The planes of a texture a frame carries, after the frame's producer is done with it.
    public byte[][] Download(D3D12Image image, int planes)
    {
        _engine.WaitForProducer(image.Sync);
        ComPtr<ID3D12Resource> texture = D3D12Engine.TextureOf(image);
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT[] footprints = Footprints(
            texture,
            planes,
            out ulong size
        );
        using ComPtr<ID3D12Resource> buffer = _engine.Memory.CreateReadbackBuffer(size);
        D3D12Recording commands = _engine.Begin();
        for (int plane = 0; plane < planes; plane++)
        {
            commands.CopyToBuffer(texture, (uint)plane, buffer, footprints[plane]);
        }

        _engine.WaitFor(_engine.Submit());
        byte[][] read = new byte[planes][];
        Access(buffer, size, memory =>
        {
            for (int plane = 0; plane < planes; plane++)
            {
                List<byte> rows = [];
                foreach (Range row in Rows(footprints[plane]))
                {
                    rows.AddRange(memory[row]);
                }

                read[plane] = [.. rows];
            }
        });
        return read;
    }

    public void Dispose()
    {
        _engine.WaitFor(_engine.Submitted);
        foreach (ComPtr<ID3D12Resource> texture in _textures)
        {
            texture.Dispose();
        }

        _engine.Dispose();
    }

    // Where each row of a plane lies in a buffer.
    private static IEnumerable<Range> Rows(D3D12_PLACED_SUBRESOURCE_FOOTPRINT plane)
    {
        int pixel = plane.Footprint.Format switch
        {
            DXGI_FORMAT.DXGI_FORMAT_R8_TYPELESS or DXGI_FORMAT.DXGI_FORMAT_R8_UNORM => 1,
            DXGI_FORMAT.DXGI_FORMAT_R8G8_TYPELESS or DXGI_FORMAT.DXGI_FORMAT_R8G8_UNORM => 2,
            _ => 4,
        };
        for (int row = 0; row < (int)plane.Footprint.Height; row++)
        {
            int start = (int)plane.Offset + (row * (int)plane.Footprint.RowPitch);
            yield return start..(start + ((int)plane.Footprint.Width * pixel));
        }
    }

    private static void Access(ComPtr<ID3D12Resource> buffer, ulong size, Action<Span<byte>> use)
    {
        // SAFETY: the mapping is the buffer's size and lasts until it is unmapped.
        unsafe
        {
            byte* mapped;
            buffer.Object.Map(0, pReadRange: null, (void**)&mapped);
            use(new Span<byte>(mapped, (int)size));
            buffer.Object.Unmap(0, pWrittenRange: null);
        }
    }

    private D3D12_PLACED_SUBRESOURCE_FOOTPRINT[] Footprints(
        ComPtr<ID3D12Resource> texture,
        int planes,
        out ulong size
    )
    {
        var footprints = new D3D12_PLACED_SUBRESOURCE_FOOTPRINT[planes];
        size = _engine.Memory.Footprints(texture, footprints, new uint[planes]);
        return footprints;
    }
}
