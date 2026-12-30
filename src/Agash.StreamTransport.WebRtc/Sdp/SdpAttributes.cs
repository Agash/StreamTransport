using System.Collections.Immutable;
using System.Globalization;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>Reads the values of single SDP attributes and lines.</summary>
internal static class SdpAttributes
{
    // "<id>[/<direction>] <uri> [<attributes>]" (RFC 8285 section 8); malformed mappings are ignored.
    internal static SdpExtension? ParseExtmap(string value)
    {
        string[] parts = value.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            return null;
        }

        string[] idAndDirection = parts[0].Split('/');
        if (
            !int.TryParse(
                idAndDirection[0],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int id
            )
        )
        {
            return null;
        }

        SdpDirection? direction =
            idAndDirection.Length > 1
                ? idAndDirection[1] switch
                {
                    "sendonly" => SdpDirection.SendOnly,
                    "recvonly" => SdpDirection.RecvOnly,
                    "inactive" => SdpDirection.Inactive,
                    _ => SdpDirection.SendRecv,
                }
                : null;
        return new SdpExtension(id, parts[1], direction, parts.Length > 2 ? parts[2].Trim() : null);
    }

    /// <summary>Whether a value starts with a keyword, and what follows it.</summary>
    /// <param name="value">The value.</param>
    /// <param name="keyword">The keyword, with its separator.</param>
    /// <param name="rest">What follows, trimmed; empty otherwise.</param>
    /// <returns>Whether it does.</returns>
    internal static bool TryAfter(string value, string keyword, out string rest)
    {
        bool starts = value.StartsWith(keyword, StringComparison.Ordinal);
        rest = starts ? value[keyword.Length..].Trim() : "";
        return starts;
    }

    // RFC 8842 section 4: tls-id-value = 20*255(ALPHA / DIGIT / "+" / "/" / "-" / "_").
    internal static bool IsTlsId(string value) =>
        value.Length is >= 20 and <= 255
        && value.All(static c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '-' or '_');

    // One "b=<type>:<value>" line (RFC 8866 section 5.8) into the bandwidth it belongs to, in bits per
    // second; false when the value is not a non-negative integer.
    internal static bool TryApplyBandwidth(string line, ref SdpBandwidth bandwidth, bool session)
    {
        int colon = line.IndexOf(':', StringComparison.Ordinal);
        if (
            colon <= 0
            || !long.TryParse(
                line.AsSpan(colon + 1).Trim(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out long value
            )
        )
        {
            return false;
        }

        // AS and CT count kilobits; saturate rather than overflow.
        long kilobits = value > long.MaxValue / 1000 ? long.MaxValue : value * 1000;
        bandwidth = line[..colon] switch
        {
            "AS" when !session => bandwidth with { ApplicationSpecific = kilobits },
            "CT" when session => bandwidth with { ConferenceTotal = kilobits },
            "TIAS" when !session => bandwidth with { TransportIndependent = value },
            "RS" => bandwidth with { RtcpSenders = value },
            "RR" => bandwidth with { RtcpReceivers = value },
            _ => bandwidth,
        };
        return true;
    }

    // RFC 4145's values less holdconn, which RFC 8842 section 5.1 forbids for DTLS; null for anything else.
    internal static SdpSetup? ParseSetup(string value) =>
        value switch
        {
            "actpass" => SdpSetup.ActPass,
            "active" => SdpSetup.Active,
            "passive" => SdpSetup.Passive,
            _ => null,
        };

    // "rtp,ice mode=setread; ect=1": the initiation methods, then parameters (RFC 6679 section 6.1);
    // unknown methods and parameters are ignored.
    internal static SdpEcnCapability? ParseEcn(string value)
    {
        string trimmed = value.Trim();
        int space = trimmed.IndexOf(' ', StringComparison.Ordinal);
        string methods = space < 0 ? trimmed : trimmed[..space];
        string? mode = null;
        string? ect = null;
        if (space > 0)
        {
            foreach (
                string parameter in trimmed[(space + 1)..]
                    .Split(
                        ';',
                        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
                    )
            )
            {
                if (parameter.StartsWith("mode=", StringComparison.Ordinal))
                {
                    mode = parameter[5..];
                }
                else if (parameter.StartsWith("ect=", StringComparison.Ordinal))
                {
                    ect = parameter[4..];
                }
            }
        }

        ImmutableArray<string> list =
        [
            .. methods.Split(
                ',',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
            ),
        ];
        return list.IsEmpty ? null : new SdpEcnCapability(list, mode, ect);
    }
}
