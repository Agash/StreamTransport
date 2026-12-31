#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body. TODO(dotnet/roslyn#85842): not needed from Roslyn 5.13 on.
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Windows.Native;

/// <summary>Text that a call returns in memory of its own.</summary>
internal static class NativeText
{
    /// <summary>Reads such a text and frees it.</summary>
    /// <safety>The text is null or ends in a zero, and was allocated for its receiver to free (CoTaskMemAlloc).</safety>
    /// <param name="text">The text.</param>
    /// <returns>The text; empty for null.</returns>
    public static unsafe string Take(char* text)
    {
        try
        {
            return unsafe(new string(text));
        }
        finally
        {
            unsafe
            {
                Marshal.FreeCoTaskMem((nint)text);
            }
        }
    }
}
