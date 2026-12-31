#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body. TODO(dotnet/roslyn#85842): not needed from Roslyn 5.13 on.
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Windows.Native;

/// <summary>A PROPVARIANT, of which the text kind is read.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PropertyVariant
{
    private const ushort WideText = 31;

    private readonly ushort _kind;
    private readonly ushort _reserved1;
    private readonly ushort _reserved2;
    private readonly ushort _reserved3;
    private readonly nint _value;
    private readonly nint _rest;

    /// <summary>Gets the text, or null when the value is something else.</summary>
    /// <safety>The value was filled in by Windows and is not cleared yet.</safety>
    public readonly unsafe string? Text =>
        _kind == WideText ? unsafe(Marshal.PtrToStringUni(_value)) : null;
}
