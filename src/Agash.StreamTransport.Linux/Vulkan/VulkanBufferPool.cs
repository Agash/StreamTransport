using System.Diagnostics.CodeAnalysis;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>
/// Buffers for uploads, each reused once the batch that copied out of it has run, so the CPU never waits for one.
/// </summary>
/// <param name="engine">The GPU.</param>
internal sealed class VulkanBufferPool(VulkanEngine engine) : IDisposable
{
    private readonly Stack<Rented> _free = new();
    private readonly Lock _gate = new();
    private bool _disposed;

    /// <summary>A buffer no batch reads, to dispose once the batch that reads it has run.</summary>
    /// <param name="size">The bytes it holds at least.</param>
    /// <returns>The buffer.</returns>
    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "The pool takes the buffer back when it is disposed, and frees it."
    )]
    public Rented Rent(int size)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            while (_free.TryPop(out Rented? rented))
            {
                if (rented.Buffer.Size >= size)
                {
                    return rented;
                }

                rented.Buffer.Dispose();
            }
        }

        return new Rented(this, new VulkanBuffer(engine, size));
    }

    /// <summary>Frees the buffers, those still in use once they come back.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            while (_free.TryPop(out Rented? rented))
            {
                rented.Buffer.Dispose();
            }
        }
    }

    private void Return(Rented rented)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                rented.Buffer.Dispose();
            }
            else
            {
                _free.Push(rented);
            }
        }
    }

    /// <summary>A buffer of the pool, which goes back when it is disposed.</summary>
    /// <param name="pool">The pool.</param>
    /// <param name="buffer">The buffer.</param>
    internal sealed class Rented(VulkanBufferPool pool, VulkanBuffer buffer) : IDisposable
    {
        /// <summary>Gets the buffer.</summary>
        public VulkanBuffer Buffer { get; } = buffer;

        /// <inheritdoc/>
        public void Dispose() => pool.Return(this);
    }
}
