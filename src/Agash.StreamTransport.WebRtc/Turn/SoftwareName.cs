using System.Reflection;
using System.Text;

namespace Agash.StreamTransport.WebRtc.Turn;

/// <summary>What the SOFTWARE attribute of requests says (RFC 8489 section 14.14).</summary>
internal static class SoftwareName
{
    private static readonly byte[] _value = Encoding.UTF8.GetBytes(
        "Agash.StreamTransport "
            + (
                typeof(SoftwareName)
                    .Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                    ?.InformationalVersion.Split('+')[0]
                ?? "0"
            )
    );

    /// <summary>Gets the name and version in UTF-8.</summary>
    public static ReadOnlySpan<byte> Value => _value;
}
