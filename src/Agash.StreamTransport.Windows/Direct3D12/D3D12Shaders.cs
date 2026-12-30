using System.Diagnostics.CodeAnalysis;
using Agash.StreamTransport.Windows.Native;
using static Agash.StreamTransport.Windows.Native.D3D12_DESCRIPTOR_HEAP_TYPE;

namespace Agash.StreamTransport.Windows.Direct3D12;

/// <summary>
/// The compute shaders on a device, and the views they read and write through. Both have one root signature:
/// constants at b0, two textures read at t0 and t1, two written at u0 and u1, and a linear clamp sampler at s0.
/// Each submission in flight has a slot of views of its own.
/// </summary>
internal sealed class D3D12Shaders : IDisposable
{
    private const int Constants = 24;
    private const int Reads = 2;
    private const int Writes = 2;
    private const int ViewsPerSlot = Reads + Writes;

    private readonly ComPtr<ID3D12Device> _device;
    private readonly ComPtr<ID3D12DescriptorHeap> _heap;
    private readonly ComPtr<ID3D12RootSignature> _rootSignature;
    private readonly ComPtr<ID3D12PipelineState> _rgbToYuv;
    private readonly ComPtr<ID3D12PipelineState> _yuvToRgb;
    private readonly ulong _cpuViews;
    private readonly ulong _gpuViews;
    private readonly uint _viewSize;

    /// <summary>Initializes a new instance of the <see cref="D3D12Shaders"/> class: the shaders on a device.</summary>
    /// <param name="device">The device, borrowed.</param>
    /// <param name="slots">The submissions that may be in flight.</param>
    public D3D12Shaders(ComPtr<ID3D12Device> device, int slots)
    {
        _device = device;
        D3D12_DESCRIPTOR_HEAP_DESC description = new()
        {
            Type = D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,
            NumDescriptors = (uint)(slots * ViewsPerSlot),
            Flags = D3D12_DESCRIPTOR_HEAP_FLAGS.D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,
        };
        ID3D12DescriptorHeap* heap;

        // SAFETY: the description is read during the call, which returns the heap with a reference.
        unsafe
        {
            device.Object.CreateDescriptorHeap(
                &description,
                ComPtr<ID3D12DescriptorHeap>.Id,
                (void**)&heap
            );
            _heap = new ComPtr<ID3D12DescriptorHeap>(heap);
            _cpuViews = _heap.Object.GetCPUDescriptorHandleForHeapStart().ptr;
            _gpuViews = _heap.Object.GetGPUDescriptorHandleForHeapStart().ptr;
            _viewSize = device.Object.GetDescriptorHandleIncrementSize(
                D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV
            );
        }

        _rootSignature = CreateRootSignature();
        _rgbToYuv = CreatePipeline("RgbToYuv.cso");
        _yuvToRgb = CreatePipeline("YuvToRgb.cso");
    }

    /// <summary>Runs the bound shader.</summary>
    /// <typeparam name="TConstants">The shader's constants, as its buffer at b0 lays them out.</typeparam>
    /// <param name="recording">The commands.</param>
    /// <param name="constants">The constants.</param>
    /// <param name="width">The threads across; the shaders run eight by eight.</param>
    /// <param name="height">The threads down.</param>
    public static void Run<TConstants>(
        D3D12Recording recording,
        TConstants constants,
        int width,
        int height
    )
        where TConstants : unmanaged
    {
        uint count = (uint)sizeof(TConstants) / sizeof(uint);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, (uint)Constants);
        ref ID3D12GraphicsCommandList list = ref recording.List.Object;

        // SAFETY: the constants are read during the call and fit the root signature's.
        unsafe
        {
            list.SetComputeRoot32BitConstants(0, count, &constants, 0);
            list.Dispatch(Groups(width), Groups(height), 1);
        }

        static uint Groups(int threads) => (uint)((threads + 7) / 8);
    }

    /// <summary>A shader, compiled for the device.</summary>
    /// <param name="shader">Which one.</param>
    /// <returns>Its pipeline state, borrowed.</returns>
    public ComPtr<ID3D12PipelineState> Pipeline(D3D12Shader shader) =>
        shader == D3D12Shader.RgbToYuv ? _rgbToYuv : _yuvToRgb;

    /// <summary>Makes a slot's views the ones the recorded commands use.</summary>
    /// <param name="recording">The commands.</param>
    /// <param name="slot">The slot.</param>
    public void Bind(D3D12Recording recording, int slot)
    {
        ref ID3D12GraphicsCommandList list = ref recording.List.Object;
        ID3D12DescriptorHeap* heap = _heap.Pointer;

        // SAFETY: the heap and the signature outlive the submission, which the engine waits for before it disposes
        // this, and the tables start inside the heap.
        unsafe
        {
            list.SetDescriptorHeaps(1, &heap);
            list.SetComputeRootSignature(_rootSignature.Pointer);
            list.SetComputeRootDescriptorTable(1, GpuView(slot, 0));
            list.SetComputeRootDescriptorTable(2, GpuView(slot, Reads));
        }
    }

    /// <summary>Points one of a slot's inputs at a texture.</summary>
    /// <param name="slot">The slot, whose earlier submission has finished.</param>
    /// <param name="index">0 or 1, for t0 or t1.</param>
    /// <param name="texture">The texture; none reads zeros.</param>
    /// <param name="format">The format it is read in.</param>
    /// <param name="arraySlice">The array slice.</param>
    /// <param name="plane">The plane.</param>
    public void Read(
        int slot,
        int index,
        ComPtr<ID3D12Resource> texture,
        DXGI_FORMAT format,
        uint arraySlice,
        uint plane
    )
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)Reads);
        D3D12_SHADER_RESOURCE_VIEW_DESC view = new()
        {
            Format = format,
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2DARRAY,
            Shader4ComponentMapping = 0x1688, // the default: each component from itself
            Texture2DArray = new D3D12_TEX2D_ARRAY_SRV
            {
                MipLevels = 1,
                FirstArraySlice = arraySlice,
                ArraySize = 1,
                PlaneSlice = plane,
            },
        };

        // SAFETY: the view goes into the slot's place in the heap.
        unsafe
        {
            _device.Object.CreateShaderResourceView(texture.Pointer, &view, CpuView(slot, index));
        }
    }

    /// <summary>Points one of a slot's outputs at a texture.</summary>
    /// <param name="slot">The slot, whose earlier submission has finished.</param>
    /// <param name="index">0 or 1, for u0 or u1.</param>
    /// <param name="texture">The texture; none drops what is written.</param>
    /// <param name="format">The format it is written in.</param>
    /// <param name="plane">The plane of a planar texture: 0 for NV12's luma, 1 for its chroma.</param>
    public void Write(
        int slot,
        int index,
        ComPtr<ID3D12Resource> texture,
        DXGI_FORMAT format,
        uint plane
    )
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)Writes);
        D3D12_UNORDERED_ACCESS_VIEW_DESC view = new()
        {
            Format = format,
            ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D,
        };
        view.Texture2D.PlaneSlice = plane;

        // SAFETY: the view goes into the slot's place in the heap.
        unsafe
        {
            _device.Object.CreateUnorderedAccessView(
                texture.Pointer,
                pCounterResource: null,
                &view,
                CpuView(slot, Reads + index)
            );
        }
    }

    public void Dispose()
    {
        _rgbToYuv.Dispose();
        _yuvToRgb.Dispose();
        _rootSignature.Dispose();
        _heap.Dispose();
    }

    private D3D12_CPU_DESCRIPTOR_HANDLE CpuView(int slot, int view) =>
        new() { ptr = (nuint)(_cpuViews + Offset(slot, view)) };

    private D3D12_GPU_DESCRIPTOR_HANDLE GpuView(int slot, int view) =>
        new() { ptr = _gpuViews + Offset(slot, view) };

    private ulong Offset(int slot, int view) => (ulong)((slot * ViewsPerSlot) + view) * _viewSize;

    private ComPtr<ID3D12RootSignature> CreateRootSignature()
    {
        D3D12_DESCRIPTOR_RANGE reads = new()
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV,
            NumDescriptors = Reads,
        };
        D3D12_DESCRIPTOR_RANGE writes = new()
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_UAV,
            NumDescriptors = Writes,
        };
        D3D12_ROOT_PARAMETER constants = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
            Constants = new D3D12_ROOT_CONSTANTS { Num32BitValues = Constants },
        };
        ReadOnlySpan<D3D12_ROOT_PARAMETER> parameters = [constants, Table(&reads), Table(&writes)];
        D3D12_STATIC_SAMPLER_DESC sampler = new()
        {
            Filter = D3D12_FILTER.D3D12_FILTER_MIN_MAG_MIP_LINEAR,
            AddressU = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressV = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressW = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            MaxLOD = float.MaxValue,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_ALL,
        };
        fixed (D3D12_ROOT_PARAMETER* first = parameters)
        {
            D3D12_ROOT_SIGNATURE_DESC description = new()
            {
                NumParameters = (uint)parameters.Length,
                pParameters = first,
                NumStaticSamplers = 1,
                pStaticSamplers = &sampler,
            };

            // SAFETY: everything the description points to is on this stack; the blob is read before it goes, and
            // the device returns the signature with a reference.
            unsafe
            {
                ID3D10Blob* serialized;
                ID3D10Blob* error;
                HResult result = NativeMethods.D3D12SerializeRootSignature(
                    &description,
                    D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1,
                    &serialized,
                    &error
                );
                using ComPtr<ID3D10Blob> blob = new(serialized);
                using ComPtr<ID3D10Blob> message = new(error);
                result.ThrowIfFailed();
                ID3D12RootSignature* signature;
                _device.Object.CreateRootSignature(
                    0,
                    blob.Object.GetBufferPointer(),
                    blob.Object.GetBufferSize(),
                    ComPtr<ID3D12RootSignature>.Id,
                    (void**)&signature
                );
                return new ComPtr<ID3D12RootSignature>(signature);
            }
        }

        static D3D12_ROOT_PARAMETER Table(D3D12_DESCRIPTOR_RANGE* range)
        {
            D3D12_ROOT_PARAMETER table = new()
            {
                ParameterType =
                    D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
                DescriptorTable = new D3D12_ROOT_DESCRIPTOR_TABLE
                {
                    NumDescriptorRanges = 1,
                    pDescriptorRanges = range,
                },
            };
            return table;
        }
    }

    [SuppressMessage(
        "Design",
        "MA0045",
        Justification = "The resource is part of the loaded assembly; reading it is a copy in memory."
    )]
    private ComPtr<ID3D12PipelineState> CreatePipeline(string shader)
    {
        using Stream stream = typeof(D3D12Shaders).Assembly.GetManifestResourceStream(shader)
            ?? throw new InvalidOperationException($"The shader {shader} is not embedded.");
        byte[] bytecode = new byte[stream.Length];
        stream.ReadExactly(bytecode);
        fixed (byte* code = bytecode)
        {
            D3D12_COMPUTE_PIPELINE_STATE_DESC description = new()
            {
                pRootSignature = _rootSignature.Pointer,
                CS = new D3D12_SHADER_BYTECODE
                {
                    pShaderBytecode = code,
                    BytecodeLength = (nuint)bytecode.Length,
                },
            };
            ID3D12PipelineState* pipeline;

            // SAFETY: the bytecode is pinned for the call, which returns the pipeline with a reference.
            unsafe
            {
                _device.Object.CreateComputePipelineState(
                    &description,
                    ComPtr<ID3D12PipelineState>.Id,
                    (void**)&pipeline
                );
                return new ComPtr<ID3D12PipelineState>(pipeline);
            }
        }
    }
}
