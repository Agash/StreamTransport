#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body. TODO(dotnet/roslyn#85842): not needed from Roslyn 5.13 on.
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Windows.Native;

/// <summary>
/// A live COM object. One holder owns the reference and disposes it; everything it is passed to borrows it.
/// </summary>
/// <typeparam name="T">The interface.</typeparam>
internal readonly struct ComPtr<T> : IDisposable, IEquatable<ComPtr<T>>
    where T : unmanaged
{
    /// <summary>Initializes a new instance of the <see cref="ComPtr{T}"/> struct: takes a pointer to an object.</summary>
    /// <safety>
    /// The pointer is null or a <typeparamref name="T"/>, whose reference lasts as long as this and every copy is used.
    /// </safety>
    /// <param name="pointer">The object.</param>
    public unsafe ComPtr(T* pointer) => Pointer = pointer;

    /// <summary>Initializes a new instance of the <see cref="ComPtr{T}"/> struct: takes the address of an object, as frames and other libraries state it.</summary>
    /// <safety>As for the pointer.</safety>
    /// <param name="address">The object.</param>
    public unsafe ComPtr(nint address) => Pointer = (T*)address;

    /// <summary>Gets the interface's identifier.</summary>
    public static Guid Id { get; } = typeof(T).GUID;

    /// <summary>Gets the object's pointer, for a native call.</summary>
    public T* Pointer { get; }

    /// <summary>Gets the object's address, for a frame or another library.</summary>
    public nint Address => (nint)Pointer;

    /// <summary>Gets a value indicating whether there is no object.</summary>
    public bool IsNull => Pointer is null;

    /// <summary>Gets the object, to call its methods.</summary>
    public ref T Object
    {
        get
        {
            if (Pointer is null)
            {
                throw new InvalidOperationException($"There is no {typeof(T).Name}.");
            }

            // SAFETY: who made this promised a live object.
            return ref unsafe(*Pointer);
        }
    }

    public static bool operator ==(ComPtr<T> left, ComPtr<T> right) => left.Equals(right);

    public static bool operator !=(ComPtr<T> left, ComPtr<T> right) => !left.Equals(right);

    /// <summary>Adds a reference, for another owner.</summary>
    /// <returns>The object, to be disposed on its own.</returns>
    public ComPtr<T> Share()
    {
        if (!IsNull)
        {
            // SAFETY: the object is alive.
            _ = unsafe(Marshal.AddRef(Address));
        }

        return this;
    }

    /// <summary>Another interface of the object.</summary>
    /// <typeparam name="TOther">The interface.</typeparam>
    /// <returns>The interface, owned by the caller.</returns>
    public ComPtr<TOther> Query<TOther>()
        where TOther : unmanaged
    {
        QueryResult<TOther>(out ComPtr<TOther> found).ThrowIfFailed();
        return found;
    }

    /// <summary>Another interface of the object, if it has it.</summary>
    /// <typeparam name="TOther">The interface.</typeparam>
    /// <param name="found">The interface, owned by the caller.</param>
    /// <returns>Whether it has it.</returns>
    public bool TryQuery<TOther>(out ComPtr<TOther> found)
        where TOther : unmanaged => !QueryResult(out found).Failed;

    /// <summary>Releases the owner's reference.</summary>
    public void Dispose()
    {
        if (!IsNull)
        {
            // SAFETY: the owner's reference, released once.
            _ = unsafe(Marshal.Release(Address));
        }
    }

    public bool Equals(ComPtr<T> other) => Pointer == other.Pointer;

    public override bool Equals([NotNullWhen(true)] object? obj) =>
        obj is ComPtr<T> other && Equals(other);

    public override int GetHashCode() => Address.GetHashCode();

    private HResult QueryResult<TOther>(out ComPtr<TOther> found)
        where TOther : unmanaged
    {
        // SAFETY: the object is alive; a call that succeeds returns the interface with a reference, and one that
        // fails null.
        unsafe
        {
            HResult result = new(
                Marshal.QueryInterface(Address, ComPtr<TOther>.Id, out nint other)
            );
            found = new ComPtr<TOther>(other);
            return result;
        }
    }
}
