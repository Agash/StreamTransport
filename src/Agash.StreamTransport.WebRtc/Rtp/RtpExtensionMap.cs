using System.Buffers.Binary;
using Agash.StreamTransport.WebRtc.Sdp;

namespace Agash.StreamTransport.WebRtc.Rtp;

/// <summary>
/// The local identifiers the two sides agreed for each extension (RFC 8285), one map for the whole
/// connection: BUNDLE requires an identifier to mean the same extension in every section (RFC 8843
/// section 9.1). Zero means the extension is not in use. Identifiers 1 to 14 travel in the one-byte form;
/// a map with a larger one writes every packet in the two-byte form, which needs no
/// <c>extmap-allow-mixed</c> since nothing is mixed (RFC 8285 section 4.1.2).
/// </summary>
/// <param name="AbsoluteCaptureTime">The abs-capture-time identifier.</param>
/// <param name="VideoTiming">The video-timing identifier.</param>
/// <param name="PlayoutDelay">The playout-delay identifier.</param>
/// <param name="TransportSequence">The transport-wide sequence number's identifier.</param>
/// <param name="Mid">The MID's identifier (RFC 9143 section 15.2).</param>
/// <param name="AudioLevel">The audio level's identifier (RFC 6464).</param>
/// <param name="VideoOrientation">The video orientation's identifier (CVO).</param>
public sealed record RtpExtensionMap(
    int AbsoluteCaptureTime,
    int VideoTiming,
    int PlayoutDelay,
    int TransportSequence = 0,
    int Mid = 0,
    int AudioLevel = 0,
    int VideoOrientation = 0
)
{
    // The transport-wide sequence number's value.
    private const int TransportSequenceLength = 2;

    private const ushort OneByteProfile = 0xBEDE;
    private const ushort TwoByteProfile = 0x1000;

    /// <summary>Gets no extensions.</summary>
    public static RtpExtensionMap None { get; } = new(0, 0, 0);

    /// <summary>Gets the identifiers this endpoint offers.</summary>
    public static RtpExtensionMap Offered { get; } = new(1, 2, 3, 4, 5, 6, 7);

    /// <summary>Gets a value indicating whether any extension is in use.</summary>
    public bool IsEmpty =>
        AbsoluteCaptureTime == 0
        && VideoTiming == 0
        && PlayoutDelay == 0
        && TransportSequence == 0
        && Mid == 0
        && AudioLevel == 0
        && VideoOrientation == 0;

    /// <summary>
    /// Gets or initializes the identifiers whose elements travel encrypted one by one (RFC 6904), from mappings under
    /// <see cref="RtpExtensionUris.Encrypted"/>.
    /// </summary>
    public RtpExtensionIdSet Encrypted { get; init; }

    /// <summary>Gets the most bytes the extension block of a packet takes, its 4-byte header included.</summary>
    public int MaximumBlockLength
    {
        get
        {
            int element = TwoByte ? 2 : 1;
            int data =
                (AbsoluteCaptureTime != 0 ? element + 8 : 0)
                + (VideoTiming != 0 ? element + Rtp.VideoTiming.Length : 0)
                + (PlayoutDelay != 0 ? element + Rtp.PlayoutDelay.Length : 0)
                + (TransportSequence != 0 ? element + TransportSequenceLength : 0)
                + (Mid != 0 ? element + RtpMid.MaximumLength : 0)
                + (AudioLevel != 0 ? element + 1 : 0)
                + (VideoOrientation != 0 ? element + 1 : 0);
            return data == 0 ? 0 : 4 + ((data + 3) / 4 * 4);
        }
    }

    private bool TwoByte =>
        AbsoluteCaptureTime > 14
        || VideoTiming > 14
        || PlayoutDelay > 14
        || TransportSequence > 14
        || Mid > 14
        || AudioLevel > 14
        || VideoOrientation > 14;

    /// <summary>The identifiers of the extensions this endpoint understands among SDP's mappings.</summary>
    /// <param name="extensions">The section's mappings.</param>
    /// <returns>The map.</returns>
    public static RtpExtensionMap From(IEnumerable<SdpExtension> extensions)
    {
        ArgumentNullException.ThrowIfNull(extensions);
        int capture = 0;
        int timing = 0;
        int delay = 0;
        int transport = 0;
        int mid = 0;
        int level = 0;
        int orientation = 0;
        RtpExtensionIdSet encrypted = default;
        RtpExtensionIdSet conflicting = Conflicting(extensions);
        foreach (SdpExtension mapping in extensions)
        {
            if (
                mapping.Id is < 1 or > 255
                || mapping.Direction == SdpDirection.Inactive
                || conflicting.Contains(mapping.Id)
            )
            {
                continue;
            }

            SdpExtension extension = mapping;
            if (mapping.Uri == RtpExtensionUris.Encrypted)
            {
                if (Unwrap(mapping) is not { } inner)
                {
                    continue;
                }

                extension = inner;
                encrypted = encrypted.With(mapping.Id);
            }

            switch (extension.Uri)
            {
                case RtpExtensionUris.AbsoluteCaptureTime:
                    capture = extension.Id;
                    break;
                case RtpExtensionUris.VideoTiming:
                    timing = extension.Id;
                    break;
                case RtpExtensionUris.PlayoutDelay:
                    delay = extension.Id;
                    break;
                case RtpExtensionUris.TransportWideSequence:
                    transport = extension.Id;
                    break;
                case RtpExtensionUris.Mid:
                    mid = extension.Id;
                    break;
                case RtpExtensionUris.AudioLevel:
                    level = extension.Id;
                    break;
                case RtpExtensionUris.VideoOrientation:
                    orientation = extension.Id;
                    break;
                default:
                    break;
            }
        }

        // Only the identifiers that ended up mapped stay encrypted.
        RtpExtensionIdSet used = default;
        foreach (int id in (int[])[capture, timing, delay, transport, mid, level, orientation])
        {
            if (id != 0 && encrypted.Contains(id))
            {
                used = used.With(id);
            }
        }

        return new RtpExtensionMap(capture, timing, delay, transport, mid, level, orientation)
        {
            Encrypted = used,
        };
    }

    /// <summary>
    /// The identifiers mapped to more than one extension. RFC 8285 section 5 gives each extension its own
    /// identifier, across BUNDLE's sections too (RFC 8843 section 9.1), so such an identifier means nothing
    /// and none of its mappings is used.
    /// </summary>
    /// <param name="extensions">The mappings.</param>
    /// <returns>The conflicting identifiers.</returns>
    public static RtpExtensionIdSet Conflicting(IEnumerable<SdpExtension> extensions)
    {
        ArgumentNullException.ThrowIfNull(extensions);
        Span<int> seen = stackalloc int[256];
        seen.Clear();
        Dictionary<int, string>? uris = null;
        RtpExtensionIdSet conflicting = default;
        foreach (SdpExtension mapping in extensions)
        {
            if (mapping.Id is < 1 or > 255)
            {
                continue;
            }

            // The encrypted form names its extension in its attributes; that is the one it maps.
            string uri =
                mapping.Uri == RtpExtensionUris.Encrypted && Unwrap(mapping) is { } inner
                    ? $"{RtpExtensionUris.Encrypted} {inner.Uri}"
                    : mapping.Uri;
            uris ??= [];
            if (seen[mapping.Id]++ > 0 && uris[mapping.Id] != uri)
            {
                conflicting = conflicting.With(mapping.Id);
            }

            uris[mapping.Id] = uri;
        }

        return conflicting;
    }

    /// <summary>
    /// The extension an encrypted mapping (RFC 6904 section 4) stands for: its URI and attributes, from the
    /// mapping's attributes; null when they name none.
    /// </summary>
    /// <param name="mapping">The <see cref="RtpExtensionUris.Encrypted"/> mapping.</param>
    /// <returns>The extension under the same identifier and direction.</returns>
    public static SdpExtension? Unwrap(SdpExtension mapping)
    {
        if (mapping.Attributes is not { Length: > 0 } attributes)
        {
            return null;
        }

        string[] parts = attributes.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        return mapping with { Uri = parts[0], Attributes = parts.Length > 1 ? parts[1] : null };
    }

    /// <summary>
    /// Writes the extension block (RFC 8285 section 4) for the values the map has identifiers for.
    /// </summary>
    /// <param name="destination">Where the block goes, right after the fixed header and CSRCs.</param>
    /// <param name="values">The values.</param>
    /// <param name="videoTimingAt">Where the video-timing value starts in the block, or -1.</param>
    /// <returns>The block's length, its header included; zero when nothing is written.</returns>
    public int Write(Span<byte> destination, in RtpExtensionValues values, out int videoTimingAt)
    {
        videoTimingAt = -1;
        bool twoByte = TwoByte;
        int at = 4;
        if (AbsoluteCaptureTime != 0 && values.AbsoluteCaptureTimeNtp is { } ntp)
        {
            at = Element(destination, at, AbsoluteCaptureTime, 8, twoByte);
            BinaryPrimitives.WriteUInt64BigEndian(destination[at..], ntp);
            at += 8;
        }

        if (VideoTiming != 0 && values.VideoTiming is { } timing)
        {
            at = Element(destination, at, VideoTiming, Rtp.VideoTiming.Length, twoByte);
            timing.Write(destination[at..]);
            videoTimingAt = at;
            at += Rtp.VideoTiming.Length;
        }

        if (PlayoutDelay != 0 && values.PlayoutDelay is { } delay)
        {
            at = Element(destination, at, PlayoutDelay, Rtp.PlayoutDelay.Length, twoByte);
            delay.Write(destination[at..]);
            at += Rtp.PlayoutDelay.Length;
        }

        if (Mid != 0 && values.Mid is { Length: > 0 } mid)
        {
            at = Element(destination, at, Mid, mid.Length, twoByte);
            at += mid.CopyTo(destination[at..]);
        }

        if (AudioLevel != 0 && values.AudioLevel is { } level)
        {
            at = Element(destination, at, AudioLevel, 1, twoByte);
            destination[at++] = level;
        }

        if (VideoOrientation != 0 && values.VideoOrientation is { } orientation)
        {
            at = Element(destination, at, VideoOrientation, 1, twoByte);
            destination[at++] = orientation;
        }

        if (at == 4)
        {
            return 0;
        }

        // Zero padding to a 32-bit word: a zero byte is padding in both forms.
        int words = (at - 4 + 3) / 4;
        destination[at..(4 + (words * 4))].Clear();
        BinaryPrimitives.WriteUInt16BigEndian(
            destination,
            twoByte ? TwoByteProfile : OneByteProfile
        );
        BinaryPrimitives.WriteUInt16BigEndian(destination[2..], (ushort)words);
        return 4 + (words * 4);
    }

    /// <summary>
    /// Reads the values of the extensions the map has identifiers for from a packet's extension block,
    /// in either form; an element with an unknown identifier, or a known one of the wrong length, is
    /// skipped.
    /// </summary>
    /// <param name="profile">The block's profile: 0xBEDE, or 0x100X for the two-byte form.</param>
    /// <param name="data">The block's data, after its 4-byte header.</param>
    /// <returns>The values.</returns>
    public RtpExtensionValues Read(ushort profile, ReadOnlySpan<byte> data)
    {
        bool twoByte = (profile & 0xFFF0) == TwoByteProfile;
        if (IsEmpty || (!twoByte && profile != OneByteProfile))
        {
            return default;
        }

        ulong? capture = null;
        VideoTiming? timing = null;
        PlayoutDelay? delay = null;
        ushort? transport = null;
        RtpMid? mid = null;
        byte? level = null;
        byte? orientation = null;
        int i = 0;
        while (i < data.Length)
        {
            if (data[i] == 0)
            {
                i++;
                continue;
            }

            int id;
            int length;
            if (twoByte)
            {
                if (i + 2 > data.Length)
                {
                    break;
                }

                id = data[i];
                length = data[i + 1];
                i += 2;
            }
            else
            {
                id = data[i] >> 4;
                length = (data[i] & 0x0F) + 1;
                i++;

                // RFC 8285 section 4.2: identifier 15 ends the block.
                if (id == 15)
                {
                    break;
                }
            }

            if (i + length > data.Length)
            {
                break;
            }

            ReadOnlySpan<byte> value = data.Slice(i, length);
            if (id == AbsoluteCaptureTime && length is 8 or 16)
            {
                capture = BinaryPrimitives.ReadUInt64BigEndian(value);
            }
            else if (id == VideoTiming)
            {
                timing = Rtp.VideoTiming.Read(value);
            }
            else if (id == PlayoutDelay)
            {
                delay = Rtp.PlayoutDelay.Read(value);
            }
            else if (id == TransportSequence && length == TransportSequenceLength)
            {
                transport = BinaryPrimitives.ReadUInt16BigEndian(value);
            }
            else if (id == Mid && RtpMid.TryCreate(value, out RtpMid tag))
            {
                mid = tag;
            }
            else if (id == AudioLevel && length >= 1)
            {
                // RFC 6464 section 3: one byte; the two-byte form may pad it.
                level = value[0];
            }
            else if (id == VideoOrientation && length >= 1)
            {
                orientation = value[0];
            }

            i += length;
        }

        return new RtpExtensionValues(capture, timing, delay, transport, mid, level, orientation);
    }

    /// <summary>
    /// Adds the transport-wide sequence number to a packet about to leave, in place: into the room its
    /// extension block's padding leaves, or by growing the block, or by giving the packet one. Every packet
    /// takes it as it is sent, whatever wrote it (media, retransmission, FEC repair), so the numbers follow
    /// the order packets reach the wire.
    /// </summary>
    /// <param name="packet">The packet's buffer, with room for <see cref="MaximumBlockLength"/> more bytes.</param>
    /// <param name="length">The packet's length.</param>
    /// <param name="sequence">The number.</param>
    /// <returns>The packet's new length, or -1 when the map has no identifier for it or the buffer no room.</returns>
    public int InsertTransportSequence(Span<byte> packet, int length, ushort sequence)
    {
        if (TransportSequence == 0 || length < RtpPacket.FixedHeaderLength)
        {
            return -1;
        }

        bool twoByte = TwoByte;
        int element = (twoByte ? 2 : 1) + TransportSequenceLength;
        int headerEnd = RtpPacket.FixedHeaderLength + ((packet[0] & 0x0F) * 4);
        if (headerEnd > length)
        {
            return -1;
        }

        int at;
        if ((packet[0] & 0x10) == 0)
        {
            // No block: one of a word, the element and its padding.
            int grow = 4 + ((element + 3) / 4 * 4);
            if (length + grow > packet.Length)
            {
                return -1;
            }

            packet[headerEnd..length].CopyTo(packet[(headerEnd + grow)..]);
            BinaryPrimitives.WriteUInt16BigEndian(
                packet[headerEnd..],
                twoByte ? TwoByteProfile : OneByteProfile
            );
            BinaryPrimitives.WriteUInt16BigEndian(
                packet[(headerEnd + 2)..],
                (ushort)((grow - 4) / 4)
            );
            packet[(headerEnd + 4)..(headerEnd + grow)].Clear();
            packet[0] |= 0x10;
            at = headerEnd + 4;
            length += grow;
        }
        else
        {
            if (headerEnd + 4 > length)
            {
                return -1;
            }

            ushort profile = BinaryPrimitives.ReadUInt16BigEndian(packet[headerEnd..]);
            bool blockTwoByte = (profile & 0xFFF0) == TwoByteProfile;
            if (twoByte && !blockTwoByte)
            {
                return -1; // A one-byte block cannot hold a two-byte identifier.
            }

            int words = BinaryPrimitives.ReadUInt16BigEndian(packet[(headerEnd + 2)..]);
            int dataStart = headerEnd + 4;
            int dataEnd = dataStart + (words * 4);
            if (dataEnd > length)
            {
                return -1;
            }

            int used = UsedLength(packet[dataStart..dataEnd], blockTwoByte);
            element = (blockTwoByte ? 2 : 1) + TransportSequenceLength;
            int room = dataEnd - (dataStart + used);
            if (room < element)
            {
                int grow = (element - room + 3) / 4 * 4;
                if (length + grow > packet.Length)
                {
                    return -1;
                }

                packet[dataEnd..length].CopyTo(packet[(dataEnd + grow)..]);
                packet[dataEnd..(dataEnd + grow)].Clear();
                BinaryPrimitives.WriteUInt16BigEndian(
                    packet[(headerEnd + 2)..],
                    (ushort)(words + (grow / 4))
                );
                length += grow;
            }

            at = dataStart + used;
            twoByte = blockTwoByte;
        }

        at = Element(packet, at, TransportSequence, TransportSequenceLength, twoByte);
        BinaryPrimitives.WriteUInt16BigEndian(packet[at..], sequence);
        return length;
    }

    // How much of an extension block's data its elements take, before the padding.
    private static int UsedLength(ReadOnlySpan<byte> data, bool twoByte)
    {
        int used = 0;
        int i = 0;
        while (i < data.Length)
        {
            if (data[i] == 0)
            {
                i++;
                continue;
            }

            int length;
            if (twoByte)
            {
                if (i + 2 > data.Length)
                {
                    break;
                }

                length = data[i + 1];
                i += 2;
            }
            else
            {
                if (data[i] >> 4 == 15)
                {
                    break;
                }

                length = (data[i] & 0x0F) + 1;
                i++;
            }

            i += length;
            used = Math.Min(i, data.Length);
        }

        return used;
    }

    private static int Element(Span<byte> destination, int at, int id, int length, bool twoByte)
    {
        if (twoByte)
        {
            destination[at] = (byte)id;
            destination[at + 1] = (byte)length;
            return at + 2;
        }

        destination[at] = (byte)((id << 4) | (length - 1));
        return at + 1;
    }
}
