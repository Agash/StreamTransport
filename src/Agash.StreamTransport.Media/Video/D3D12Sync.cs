#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body. TODO(dotnet/roslyn#85842): not needed from Roslyn 5.13 on.
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Media;

/// <summary>
/// When a Direct3D 12 resource is ready: after the work already submitted to <see cref="ProducerQueue"/>, or when
/// <see cref="Fence"/> reaches <see cref="Value"/>. Both zero means it is ready when the frame is delivered.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct D3D12Sync
{
    /// <summary>Initializes a new instance of the <see cref="D3D12Sync"/> struct: a resource's synchronisation.</summary>
    /// <param name="producerQueue">The ID3D12CommandQueue the resource was written on, or zero.</param>
    /// <param name="fence">An ID3D12Fence to wait on, or zero.</param>
    /// <param name="value">The value <paramref name="fence"/> reaches when the resource is ready.</param>
    /// <param name="releaseQueue">
    /// An ID3D12CommandQueue the producer finishes before it writes the resource again, or zero.
    /// </param>
    /// <safety>Each address is zero or of the named object, which lives as long as the frame that carries it.</safety>
    public unsafe D3D12Sync(
        nint producerQueue = 0,
        nint fence = 0,
        ulong value = 0,
        nint releaseQueue = 0
    )
    {
        ProducerQueue = producerQueue;
        Fence = fence;
        Value = value;
        ReleaseQueue = releaseQueue;
    }

    /// <summary>Gets the ID3D12CommandQueue the resource was written on, or zero.</summary>
    public nint ProducerQueue { get; }

    /// <summary>Gets an ID3D12Fence to wait on, or zero.</summary>
    public nint Fence { get; }

    /// <summary>Gets the value <see cref="Fence"/> reaches when the resource is ready.</summary>
    public ulong Value { get; }

    /// <summary>
    /// Gets an ID3D12CommandQueue the producer finishes before it writes the resource again, or zero. A consumer whose GPU
    /// reads run after the call returns makes this queue wait for them (on a fence of its own) before returning, and
    /// reads the resource in place instead of keeping the frame.
    /// </summary>
    public nint ReleaseQueue { get; }
}
