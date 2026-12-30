using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>The lines of a description before its first media description.</summary>
internal sealed class SdpSessionSection : SdpSection
{
    private long _id;
    private long _version;

    public long Id => _id;

    public long Version => _version;

    public ImmutableArray<string>? BundleGroup { get; private set; }

    protected override bool IsSession => true;

    /// <summary>Reads the <c>o=</c> line's session id and version (RFC 8866 section 5.2).</summary>
    /// <param name="value">The line's value.</param>
    public void ReadOrigin(string value)
    {
        string[] fields = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length >= 3)
        {
            _ = long.TryParse(
                fields[1],
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out _id
            );
            _ = long.TryParse(
                fields[2],
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out _version
            );
        }
    }

    /// <inheritdoc/>
    public override void Apply(string name, string value)
    {
        if (name == "group" && SdpAttributes.TryAfter(value, "BUNDLE", out string mids))
        {
            BundleGroup = ImmutableCollectionsMarshal.AsImmutableArray(
                mids.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            );
        }
        else
        {
            base.Apply(name, value);
        }
    }
}
