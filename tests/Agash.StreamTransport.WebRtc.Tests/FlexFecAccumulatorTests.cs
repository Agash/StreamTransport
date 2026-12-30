using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Agash.StreamTransport.WebRtc.Rtp;

namespace Agash.StreamTransport.WebRtc.Tests;

// The in-place parity builder makes the same repair as FlexFec.BuildRepair from the same packets.
[TestClass]
public sealed class FlexFecAccumulatorTests
{
    private static readonly TimeSpan _window = TimeSpan.FromSeconds(1);

    // RFC 8627 section 1.1.8: no repair reaches back further than the repair window.
    [TestMethod]
    public void GroupInterruptedByAPause_StartsAgainAfterIt()
    {
        FlexFecAccumulator accumulator = new();
        Random random = new(3);
        accumulator.Add(Packet(random, 1, marker: true), TimeSpan.Zero, _window);
        TimeSpan after = _window + TimeSpan.FromMilliseconds(1);
        byte[][] later = [Packet(random, 2, marker: false), Packet(random, 3, marker: true)];

        accumulator.Add(later[0], after, _window);
        Assert.IsFalse(accumulator.TryComplete(2, out _));
        accumulator.Add(later[1], after, _window);

        Assert.IsTrue(accumulator.TryComplete(2, out ReadOnlySpan<byte> repair));
        Assert.AreSequenceEqual(
            FlexFec.BuildRepair([Source(later[0]), Source(later[1])]),
            repair.ToArray()
        );
    }

    [TestMethod]
    [DataRow("repair-window=200000", 200)]
    [DataRow("repair-window=5000000", 1000)]
    [DataRow(null, 1000)]
    public void RepairWindow_IsThePeersUpToOurs(string? parameters, int milliseconds) =>
        Assert.AreEqual(
            TimeSpan.FromMilliseconds(milliseconds),
            FlexFec.RepairWindow(FlexFec.Codec(100) with { FormatParameters = parameters })
        );

    [TestMethod]
    [DataRow(1)]
    [DataRow(5)]
    [DataRow(15)]
    [DataRow(46)]
    [DataRow(110)]
    public void Repairs_MatchTheReferenceBuilder_GroupAfterGroup(int groupSize)
    {
        FlexFecAccumulator accumulator = new();
        Random random = new(7);
        ushort sequence = 65_530;
        for (int group = 0; group < 3; group++)
        {
            List<FecSourcePacket> sources = [];
            ReadOnlySpan<byte> repair = default;
            for (int i = 0; i < groupSize; i++)
            {
                byte[] rtp = Packet(random, sequence++, marker: i == groupSize - 1);
                sources.Add(Source(rtp));
                accumulator.Add(rtp, TimeSpan.Zero, _window);
                bool complete = accumulator.TryComplete(groupSize, out repair);
                Assert.AreEqual(i == groupSize - 1, complete);
            }

            Assert.AreSequenceEqual(
                FlexFec.BuildRepair(CollectionsMarshal.AsSpan(sources)),
                repair.ToArray()
            );
        }
    }

    [TestMethod]
    public void Recover_FromTheAccumulatedRepair_RestoresTheLostPacket()
    {
        FlexFecAccumulator accumulator = new();
        Random random = new(11);
        Dictionary<ushort, FecSourcePacket> received = [];
        byte[]? lost = null;
        ReadOnlySpan<byte> repair = default;
        for (ushort sequence = 100; sequence < 110; sequence++)
        {
            byte[] rtp = Packet(random, sequence, marker: false);
            accumulator.Add(rtp, TimeSpan.Zero, _window);
            if (sequence == 104)
            {
                lost = rtp;
            }
            else
            {
                received[sequence] = Source(rtp);
            }

            _ = accumulator.TryComplete(10, out repair);
        }

        byte[] body = new byte[2048];
        FecRecoveredPacket? recovered = FlexFec.TryRecover(
            repair,
            s => received.TryGetValue(s, out FecSourcePacket p) ? p : null,
            body,
            out FecRecoveredPacket r
        )
            ? r
            : null;

        Assert.IsNotNull(recovered);
        Assert.AreEqual((ushort)104, recovered.Value.SequenceNumber);
        // ! The test fails here when there is none.
        Assert.AreSequenceEqual(lost![12..], body[..recovered.Value.BodyLength]);
    }

    private static byte[] Packet(Random random, ushort sequence, bool marker)
    {
        byte[] rtp = new byte[12 + random.Next(1, 1200)];
        random.NextBytes(rtp.AsSpan(12));
        rtp[0] = 0x80;
        rtp[1] = (byte)((marker ? 0x80 : 0) | 96);
        BinaryPrimitives.WriteUInt16BigEndian(rtp.AsSpan(2), sequence);
        BinaryPrimitives.WriteUInt32BigEndian(rtp.AsSpan(4), (uint)random.Next());
        BinaryPrimitives.WriteUInt32BigEndian(rtp.AsSpan(8), 0xAAAA_0001);
        return rtp;
    }

    private static FecSourcePacket Source(byte[] rtp) =>
        new(
            BinaryPrimitives.ReadUInt16BigEndian(rtp.AsSpan(2)),
            (byte)(rtp[0] & 0x3F),
            rtp[1],
            BinaryPrimitives.ReadUInt32BigEndian(rtp.AsSpan(4)),
            rtp.AsMemory(12)
        );
}
