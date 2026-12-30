using Agash.StreamTransport.WebRtc.Rtp;

namespace Agash.StreamTransport.WebRtc.Tests;

[TestClass]
public sealed class RtxTests
{
    [TestMethod]
    public void WrapThenUnwrap_RecoversOriginalPacket()
    {
        byte[] payload = [0x01, 0x02, 0x03, 0x04, 0x05];
        byte[] original = new byte[64];
        int originalLength = RtpPacket.Write(
            original,
            marker: true,
            payloadType: 96,
            sequenceNumber: 5000,
            timestamp: 0x12345678,
            ssrc: 0xAAAA_BBBB,
            payload
        );

        byte[] rtx = new byte[128];
        Assert.IsTrue(
            RtxStream.TryWrap(
                original.AsSpan(0, originalLength),
                rtx,
                rtxPayloadType: 97,
                rtxSsrc: 0xAAAA_BBBC,
                rtxSequence: 10,
                out int rtxLength
            )
        );

        // The RTX packet carries the RTX PT/SSRC/seq.
        Assert.IsTrue(RtpPacket.TryParse(rtx.AsSpan(0, rtxLength), out RtpHeader rtxHeader, out _));
        Assert.AreEqual(97, rtxHeader.PayloadType);
        Assert.AreEqual(0xAAAA_BBBCu, rtxHeader.Ssrc);
        Assert.AreEqual(10, rtxHeader.SequenceNumber);

        byte[] recovered = new byte[64];
        Assert.IsTrue(
            RtxStream.TryUnwrap(
                rtx.AsSpan(0, rtxLength),
                recovered,
                originalPayloadType: 96,
                originalSsrc: 0xAAAA_BBBB,
                out int recoveredLength
            )
        );

        Assert.IsTrue(
            RtpPacket.TryParse(
                recovered.AsSpan(0, recoveredLength),
                out RtpHeader header,
                out ReadOnlySpan<byte> recoveredPayload
            )
        );
        Assert.AreEqual(96, header.PayloadType);
        Assert.AreEqual(0xAAAA_BBBBu, header.Ssrc);
        Assert.AreEqual(5000, header.SequenceNumber);
        Assert.AreEqual(0x12345678u, header.Timestamp);
        Assert.IsTrue(header.Marker);
        Assert.AreSequenceEqual(payload, recoveredPayload.ToArray());
    }

    // RFC 4588 section 4: the retransmission carries the original's CSRC list and header extension, right
    // after the fixed header, and not its padding.
    [TestMethod]
    public void WrapThenUnwrap_KeepsCsrcsAndExtensionsAndDropsPadding()
    {
        byte[] csrc = [1, 2, 3, 4];
        byte[] extension = [0xBE, 0xDE, 0, 1, 0x10, 0x7F, 0, 0];
        byte[] payload = [9, 8, 7];
        byte[] start = [0x80, 0xE0, 0x13, 0x88, 0, 0, 0, 5, 0, 0, 0, 1];
        byte[] expected = [.. start, .. csrc, .. extension, .. payload];
        expected[0] |= 0x11; // X, one CSRC
        byte[] original = [.. expected, 0, 0, 3];
        original[0] |= 0x20; // P

        byte[] rtx = new byte[64];
        Assert.IsTrue(RtxStream.TryWrap(original, rtx, 97, 2, 10, out int rtxLength));
        Assert.AreSequenceEqual(
            expected[12..24],
            rtx[12..24],
            "the CSRC list and the extension follow the fixed header"
        );
        Assert.AreSequenceEqual(new byte[] { 0x13, 0x88 }, rtx[24..26], "then the OSN");
        Assert.AreEqual(expected.Length + 2, rtxLength);

        byte[] back = new byte[64];
        Assert.IsTrue(RtxStream.TryUnwrap(rtx.AsSpan(0, rtxLength), back, 96, 1, out int length));
        Assert.AreSequenceEqual(expected, back[..length]);
    }

    [TestMethod]
    public void SendHistory_StoresAndRetrieves_UntilEvicted()
    {
        var history = new RtpSendHistory(capacity: 4);
        byte[] packet = new byte[20];
        for (ushort seq = 1; seq <= 3; seq++)
        {
            packet[3] = (byte)seq;
            history.Store(seq, packet.AsSpan(0, 20));
        }

        byte[] got = new byte[RtpSendHistory.MaximumPacketLength];
        Assert.IsTrue(history.TryCopy(2, got, out int length));
        Assert.AreEqual(20, length);
        Assert.AreEqual(2, got[3]);

        // Storing seq 5 evicts seq 1 (both map to slot 1 in a capacity-4 buffer).
        history.Store(5, packet);
        Assert.IsFalse(history.TryCopy(1, got, out _));
        Assert.IsTrue(history.TryCopy(5, got, out _));
    }

    [TestMethod]
    public void SendHistory_RepeatsAPacketOnceUntilItHadTimeToArrive()
    {
        RtpSendHistory history = new();
        var spacing = TimeSpan.FromMilliseconds(50);
        byte[] got = new byte[RtpSendHistory.MaximumPacketLength];
        history.Store(7, new byte[20]);

        Assert.IsTrue(history.TryTakeForRepeat(7, TimeSpan.Zero, spacing, got, out _));
        var left = TimeSpan.FromMilliseconds(200);
        Assert.IsFalse(history.TryTakeForRepeat(7, left, spacing, got, out _), "still queued");

        history.OnRepeated(7, left);
        Assert.IsFalse(
            history.TryTakeForRepeat(7, left + (spacing / 2), spacing, got, out _),
            "on its way"
        );
        Assert.IsTrue(history.TryTakeForRepeat(7, left + spacing, spacing, got, out _), "lost too");
    }

    [TestMethod]
    public void MissingPackets_BeforeACompletedFrame_AreNotAskedForAgain()
    {
        MissingPackets packets = new();
        List<ushort> asked = [];
        packets.OnReceived(65533, 0, asked, out _);
        packets.OnReceived(3, 0, asked, out _);
        Assert.AreSequenceEqual(new ushort[] { 65534, 65535, 0, 1, 2 }, asked);

        packets.ClearUpTo(0);

        asked.Clear();
        packets.GetDueResends(20_000, 20_000, asked, out bool keyframe);
        Assert.AreSequenceEqual(
            new ushort[] { 1, 2 },
            asked,
            Microsoft.VisualStudio.TestTools.UnitTesting.SequenceOrder.InAnyOrder
        );
        Assert.IsFalse(keyframe);
    }
}
