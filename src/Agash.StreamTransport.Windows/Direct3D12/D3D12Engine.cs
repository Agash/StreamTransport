using Agash.StreamTransport.Media;
using Agash.StreamTransport.Windows.Native;
using static Agash.StreamTransport.Windows.Native.D3D12_COMMAND_LIST_TYPE;
using static Agash.StreamTransport.Windows.Native.D3D12_FENCE_FLAGS;

namespace Agash.StreamTransport.Windows.Direct3D12;

/// <summary>
/// Compute work on one Direct3D 12 device: a queue with a fence, and a ring of command allocators reused once the
/// fence shows their work finished. It is counted: frames it produced carry its fence, so whatever holds such
/// frames holds the engine too, and the last holder's release destroys it.
/// </summary>
internal sealed class D3D12Engine : IDisposable
{
    private const int Ring = 8;

    private readonly ComPtr<ID3D12Device> _device;
    private readonly ComPtr<ID3D12CommandQueue> _queue;
    private readonly ComPtr<ID3D12Fence> _fence;
    private readonly ComPtr<ID3D12Fence> _ordering;
    private readonly ComPtr<ID3D12GraphicsCommandList> _list;
    private readonly Submission[] _ring = new Submission[Ring];
    private readonly AutoResetEvent _reached = new(initialState: false);
    private readonly D3D12Shaders? _shaders;
    private ulong _ordered;
    private int _holders = 1;
    private int _slot = -1;
    private bool _recording;

    /// <summary>Initializes a new instance of the <see cref="D3D12Engine"/> class: an engine on a device, which it adds a reference to.</summary>
    /// <param name="device">The device.</param>
    /// <param name="direct">
    /// Run on a direct queue, which can also be handed to libraries that need one; a compute queue otherwise.
    /// </param>
    public D3D12Engine(ComPtr<ID3D12Device> device, bool direct = false)
    {
        D3D12_COMMAND_LIST_TYPE type = direct
            ? D3D12_COMMAND_LIST_TYPE_DIRECT
            : D3D12_COMMAND_LIST_TYPE_COMPUTE;
        _device = device.Share();
        Memory = new D3D12Memory(_device);
        try
        {
            // SAFETY: every description is read during its call, and every call returns its object with a reference.
            unsafe
            {
                LUID luid = _device.Object.GetAdapterLuid();
                Adapter = GpuIdentity.FromAdapterLuid(
                    ((ulong)(uint)luid.HighPart << 32) | luid.LowPart
                );

                D3D12_COMMAND_QUEUE_DESC description = new() { Type = type };
                ID3D12CommandQueue* queue;
                _device.Object.CreateCommandQueue(
                    &description,
                    ComPtr<ID3D12CommandQueue>.Id,
                    (void**)&queue
                );
                _queue = new ComPtr<ID3D12CommandQueue>(queue);
                for (int i = 0; i < Ring; i++)
                {
                    ID3D12CommandAllocator* allocator;
                    _device.Object.CreateCommandAllocator(
                        type,
                        ComPtr<ID3D12CommandAllocator>.Id,
                        (void**)&allocator
                    );
                    _ring[i].Allocator = new ComPtr<ID3D12CommandAllocator>(allocator);
                }

                ID3D12GraphicsCommandList* list;
                _device.Object.CreateCommandList(
                    0,
                    type,
                    _ring[0].Allocator.Pointer,
                    pInitialState: null,
                    ComPtr<ID3D12GraphicsCommandList>.Id,
                    (void**)&list
                );
                _list = new ComPtr<ID3D12GraphicsCommandList>(list);
                _list.Object.Close();
            }

            // Shared, so a native Direct3D 11 device can wait for this engine's work (D3D11Bridge).
            _fence = CreateFence(D3D12_FENCE_FLAG_SHARED);
            _ordering = CreateFence(D3D12_FENCE_FLAG_NONE);
            _shaders = new D3D12Shaders(_device, Ring);
        }
        catch
        {
            Destroy();
            throw;
        }
    }

    /// <summary>Gets the device, borrowed.</summary>
    public ComPtr<ID3D12Device> Device => _device;

    /// <summary>Gets the engine's command queue, borrowed.</summary>
    public ComPtr<ID3D12CommandQueue> Queue => _queue;

    /// <summary>Gets the textures and buffers of the device.</summary>
    public D3D12Memory Memory { get; }

    /// <summary>Gets the adapter the device is on.</summary>
    public GpuIdentity Adapter { get; }

    /// <summary>Gets the fence the engine's queue signals as its work completes, borrowed.</summary>
    public ComPtr<ID3D12Fence> Fence => _fence;

    /// <summary>Gets the fence value of the last submitted work.</summary>
    public ulong Submitted { get; private set; }

    /// <summary>Gets the fence value the engine's queue has reached.</summary>
    public ulong Completed =>
        // SAFETY: the method takes no pointer.
        unsafe(_fence.Object.GetCompletedValue());

    /// <summary>The device a resource was made on.</summary>
    /// <param name="resource">The resource.</param>
    /// <returns>The device, owned by the caller.</returns>
    public static ComPtr<ID3D12Device> DeviceOf(ComPtr<ID3D12Resource> resource)
    {
        ID3D12Device* device;

        // SAFETY: a resource is a child of a device, which the call returns with a reference.
        unsafe
        {
            ((ID3D12DeviceChild*)resource.Pointer)->GetDevice(
                ComPtr<ID3D12Device>.Id,
                (void**)&device
            );
            return new ComPtr<ID3D12Device>(device);
        }
    }

    /// <summary>The texture a frame states.</summary>
    /// <param name="image">The frame's image, while the frame is lent or kept.</param>
    /// <returns>The texture, borrowed.</returns>
    public static ComPtr<ID3D12Resource> TextureOf(D3D12Image image) =>
        // SAFETY: a frame's producer states an ID3D12Resource, and keeps it alive while it lends the frame.
        unsafe(new ComPtr<ID3D12Resource>(image.Resource));

    /// <summary>Whether a resource was made on this engine's device.</summary>
    /// <param name="resource">The resource.</param>
    /// <returns>Whether it was.</returns>
    public bool Owns(ComPtr<ID3D12Resource> resource)
    {
        using ComPtr<ID3D12Device> device = DeviceOf(resource);
        return device == _device;
    }

    /// <summary>A texture of this engine as a frame states it.</summary>
    /// <param name="texture">The texture.</param>
    /// <param name="done">The fence value its picture is finished at.</param>
    /// <param name="readOnQueue">Whether its reader has this engine's queue wait for its reads.</param>
    /// <returns>The image.</returns>
    public D3D12Image ImageOf(
        ComPtr<ID3D12Resource> texture,
        ulong done,
        bool readOnQueue = false
    ) =>
        // SAFETY: the texture is held by who hands the frame on, and the engine outlives its frames.
        unsafe(
            new D3D12Image(
                texture.Address,
                0,
                Adapter,
                new D3D12Sync(
                    fence: _fence.Address,
                    value: done,
                    releaseQueue: readOnQueue ? Queue.Address : 0
                )
            )
        );

    /// <summary>Starts recording copies.</summary>
    /// <returns>The commands, to be submitted.</returns>
    public D3D12Recording Begin() => Open(default);

    /// <summary>Starts recording a shader's run.</summary>
    /// <param name="shader">The shader.</param>
    /// <returns>The run, whose commands are to be submitted.</returns>
    public D3D12Pass Begin(D3D12Shader shader)
    {
        D3D12Recording recording = Open(_shaders!.Pipeline(shader));
        _shaders.Bind(recording, _slot);
        return new D3D12Pass(_shaders, recording, _slot);
    }

    /// <summary>Submits what was recorded.</summary>
    /// <returns>The value the fence reaches when it is done.</returns>
    public ulong Submit()
    {
        // SAFETY: the list is closed, and its allocator is left alone until the fence reaches the value.
        unsafe
        {
            _list.Object.Close();
            _recording = false;
            var list = (ID3D12CommandList*)_list.Pointer;
            _queue.Object.ExecuteCommandLists(1, &list);
            _queue.Object.Signal(_fence.Pointer, ++Submitted);
        }

        _ring[_slot].Done = Submitted;
        return Submitted;
    }

    /// <summary>Makes the engine's queue wait for a producer: a fence value, or its queue's work so far.</summary>
    /// <param name="sync">The producer's synchronisation.</param>
    public void WaitForProducer(D3D12Sync sync)
    {
        // SAFETY: a frame's producer keeps the fence and the queue it states alive while it lends the frame.
        unsafe
        {
            if (sync.Fence != 0)
            {
                _queue.Object.Wait((ID3D12Fence*)sync.Fence, sync.Value);
            }
            else if (sync.ProducerQueue != 0)
            {
                // The producer's queue signals a fence of ours after its submitted work; ours waits for it.
                new ComPtr<ID3D12CommandQueue>(sync.ProducerQueue).Object.Signal(
                    _ordering.Pointer,
                    ++_ordered
                );
                _queue.Object.Wait(_ordering.Pointer, _ordered);
            }
        }
    }

    /// <summary>
    /// Makes the queue a frame's producer finishes before it writes the frame again wait, on the GPU, for this
    /// engine's work.
    /// </summary>
    /// <param name="sync">The producer's synchronisation, which names the queue.</param>
    /// <param name="value">The value of this engine's fence to wait for.</param>
    public void ReleaseTo(D3D12Sync sync, ulong value)
    {
        // SAFETY: a frame's producer keeps the queue it states alive while it lends the frame.
        unsafe
        {
            new ComPtr<ID3D12CommandQueue>(sync.ReleaseQueue).Object.Wait(_fence.Pointer, value);
        }
    }

    /// <summary>Blocks until the fence reaches a value.</summary>
    /// <param name="value">The value.</param>
    public void WaitFor(ulong value)
    {
        if (Completed < value)
        {
            // SAFETY: the event lives as long as the engine, which waits for it here.
            unsafe
            {
                _fence.Object.SetEventOnCompletion(
                    value,
                    _reached.SafeWaitHandle.DangerousGetHandle()
                );
            }

            _ = _reached.WaitOne();
        }
    }

    /// <summary>Adds a holder.</summary>
    /// <returns>The engine.</returns>
    public D3D12Engine Hold()
    {
        _ = Interlocked.Increment(ref _holders);
        return this;
    }

    /// <summary>Releases a holder; the last one destroys the engine once its work is done.</summary>
    public void Dispose()
    {
        if (Interlocked.Decrement(ref _holders) == 0)
        {
            WaitFor(Submitted);
            Destroy();
        }
    }

    private void Destroy()
    {
        _shaders?.Dispose();
        _list.Dispose();
        foreach (Submission submission in _ring)
        {
            submission.Allocator.Dispose();
        }

        _ordering.Dispose();
        _fence.Dispose();
        _queue.Dispose();
        _device.Dispose();
        _reached.Dispose();
    }

    // The next slot of the ring, once its last work has finished, with the list recording into it.
    private D3D12Recording Open(ComPtr<ID3D12PipelineState> pipeline)
    {
        _slot = (_slot + 1) % Ring;
        WaitFor(_ring[_slot].Done);
        ComPtr<ID3D12CommandAllocator> allocator = _ring[_slot].Allocator;

        // SAFETY: the GPU is done with the allocator's memory, and the list records into nothing else.
        unsafe
        {
            if (_recording)
            {
                // A recording given up for an exception: it is closed, and dropped by the reset.
                _list.Object.Close();
            }

            allocator.Object.Reset();
            _list.Object.Reset(allocator.Pointer, pipeline.Pointer);
        }

        _recording = true;
        return new D3D12Recording(_list);
    }

    private ComPtr<ID3D12Fence> CreateFence(D3D12_FENCE_FLAGS flags)
    {
        ID3D12Fence* fence;

        // SAFETY: the call returns the fence with a reference.
        unsafe
        {
            _device.Object.CreateFence(0, flags, ComPtr<ID3D12Fence>.Id, (void**)&fence);
            return new ComPtr<ID3D12Fence>(fence);
        }
    }

    // A command allocator, and the fence value its last work is done at.
    private struct Submission
    {
        public ComPtr<ID3D12CommandAllocator> Allocator;
        public ulong Done;
    }
}
