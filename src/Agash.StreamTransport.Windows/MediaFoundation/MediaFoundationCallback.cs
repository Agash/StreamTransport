#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body. TODO(dotnet/roslyn#85842): not needed from Roslyn 5.13 on.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Windows.Native;

namespace Agash.StreamTransport.Windows.MediaFoundation;

/// <summary>
/// Passes a reader's answers on, on a Media Foundation work queue thread: an IMFSourceReaderCallback for native
/// code. Each reader holds a reference to the COM object, which keeps this alive after its owner disposed it.
/// </summary>
internal sealed class MediaFoundationCallback : IDisposable
{
    private const int Ok = 0;
    private const int NoInterface = unchecked((int)0x80004002);

    private static readonly Guid _unknown = new(
        0x00000000,
        0x0000,
        0x0000,
        0xC0,
        0x00,
        0x00,
        0x00,
        0x00,
        0x00,
        0x00,
        0x46
    );
    private static readonly Guid _sourceReaderCallback = new(
        0xDEEC8D99,
        0xFA1D,
        0x4D82,
        0x84,
        0xC2,
        0x2C,
        0x89,
        0x69,
        0x94,
        0x48,
        0x67
    );

    // Native code keeps the table's address: a field of this kind is never moved.
    [FixedAddressValueType]
    private static readonly Methods _table = CreateTable();

    private readonly Action<MediaFoundationAnswer> _answered;
    private readonly Action _flushed;
    private readonly ComObject* _object;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="MediaFoundationCallback"/> class: a callback.</summary>
    /// <param name="answered">Takes each answer; nothing may escape into native code, so it handles its failures.</param>
    /// <param name="flushed">Told when a flush is done.</param>
    public MediaFoundationCallback(Action<MediaFoundationAnswer> answered, Action flushed)
    {
        _answered = answered;
        _flushed = flushed;

        // SAFETY: the memory is the object's alone until its last reference is released.
        unsafe
        {
            _object = (ComObject*)NativeMemory.Alloc((nuint)sizeof(ComObject));
            *_object = new ComObject
            {
                Methods = (Methods*)Unsafe.AsPointer(ref Unsafe.AsRef(in _table)),
                Owner = GCHandle<MediaFoundationCallback>.ToIntPtr(
                    new GCHandle<MediaFoundationCallback>(this)
                ),
                References = 1,
            };
        }
    }

    /// <summary>Gets the COM object, for a reader that adds a reference of its own.</summary>
    public void* Pointer
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _object;
        }
    }

    /// <summary>Releases the owner's reference.</summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;

            // SAFETY: the owner's reference, released once.
            _ = unsafe(ReleaseReference(_object));
        }
    }

    private static Methods CreateTable()
    {
        // SAFETY: only COM calls the methods, each with an object of this kind.
        unsafe
        {
            return new Methods
            {
                QueryInterface = &QueryInterface,
                AddRef = &AddRef,
                Release = &Release,
                OnReadSample = &OnReadSample,
                OnFlush = &OnFlush,
                OnEvent = &OnEvent,
            };
        }
    }

    /// <safety>The object has a reference, which is given up.</safety>
    private static unsafe uint ReleaseReference(ComObject* self)
    {
        unsafe
        {
            int left = Interlocked.Decrement(ref self->References);
            if (left == 0)
            {
                GCHandle<MediaFoundationCallback>.FromIntPtr(self->Owner).Dispose();
                NativeMemory.Free(self);
            }

            return (uint)left;
        }
    }

    /// <safety>The object has a reference.</safety>
    private static unsafe MediaFoundationCallback OwnerOf(ComObject* self) =>
        unsafe(GCHandle<MediaFoundationCallback>.FromIntPtr(self->Owner).Target);

    /// <safety>Called by COM, with an object of this kind that has a reference.</safety>
    [UnmanagedCallersOnly]
    private static unsafe int QueryInterface(ComObject* self, Guid* id, void** result)
    {
        unsafe
        {
            if (*id != _unknown && *id != _sourceReaderCallback)
            {
                *result = null;
                return NoInterface;
            }

            _ = Interlocked.Increment(ref self->References);
            *result = self;
            return Ok;
        }
    }

    /// <safety>Called by COM, with an object of this kind that has a reference.</safety>
    [UnmanagedCallersOnly]
    private static unsafe uint AddRef(ComObject* self) =>
        (uint)Interlocked.Increment(ref unsafe(self->References));

    /// <safety>Called by COM, with an object of this kind that has a reference.</safety>
    [UnmanagedCallersOnly]
    private static unsafe uint Release(ComObject* self) => unsafe(ReleaseReference(self));

    /// <safety>Called by a reader, with an object of this kind and a sample lent for the call.</safety>
    [UnmanagedCallersOnly]
    private static unsafe int OnReadSample(
        ComObject* self,
        int status,
        uint stream,
        MF_SOURCE_READER_FLAG flags,
        long time,
        IMFSample* sample
    )
    {
        unsafe
        {
            OwnerOf(self)
                ._answered(
                    new MediaFoundationAnswer(
                        new HResult(status),
                        flags,
                        time,
                        new ComPtr<IMFSample>(sample)
                    )
                );
        }

        return Ok;
    }

    /// <safety>Called by a reader, with an object of this kind.</safety>
    [UnmanagedCallersOnly]
    private static unsafe int OnFlush(ComObject* self, uint stream)
    {
        unsafe
        {
            OwnerOf(self)._flushed();
        }

        return Ok;
    }

    // Events of the source are not used.
    [UnmanagedCallersOnly]
    private static int OnEvent(ComObject* self, uint stream, void* mediaEvent) => Ok;

    [StructLayout(LayoutKind.Sequential)]
    private struct ComObject
    {
        public Methods* Methods;
        public nint Owner;
        public int References;
    }

    // IMFSourceReaderCallback's methods, in the order mfreadwrite.h declares them.
    private struct Methods
    {
        public delegate* unmanaged<ComObject*, Guid*, void**, int> QueryInterface;
        public delegate* unmanaged<ComObject*, uint> AddRef;
        public delegate* unmanaged<ComObject*, uint> Release;
        public delegate* unmanaged<
            ComObject*,
            int,
            uint,
            MF_SOURCE_READER_FLAG,
            long,
            IMFSample*,
            int> OnReadSample;
        public delegate* unmanaged<ComObject*, uint, int> OnFlush;
        public delegate* unmanaged<ComObject*, uint, void*, int> OnEvent;
    }
}
