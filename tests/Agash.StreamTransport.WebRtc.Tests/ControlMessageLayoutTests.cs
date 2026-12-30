using System.Buffers.Binary;
using Agash.StreamTransport.WebRtc.Ice.Sockets;

namespace Agash.StreamTransport.WebRtc.Tests;

/// <summary>
/// The control messages beside a datagram, written and read in both layouts, so that each system's is tested
/// on every other one too.
/// </summary>
[TestClass]
public sealed class ControlMessageLayoutTests
{
    [TestMethod]
    [DataRow(16, 8, 24)]
    [DataRow(12, 4, 16)]
    public void WriteNumber_ThenTryRead_GivesTheMessage(int header, int alignment, int size)
    {
        ControlMessageLayout layout = new(header, alignment);
        byte[] control = new byte[layout.NumberSize];

        layout.WriteNumber(control, level: 41, type: 67, value: 0xB9);

        Assert.HasCount(size, control);
        ReadOnlySpan<byte> left = control;
        Assert.IsTrue(layout.TryRead(ref left, out ControlMessage message));
        Assert.AreEqual((41, 67), (message.Level, message.Type));
        Assert.AreEqual(4, message.Data.Length);
        Assert.AreEqual((byte)0xB9, message.Data[0]);
        Assert.IsFalse(layout.TryRead(ref left, out _));
    }

    // The kernel ends a one-byte message without its padding when it is the last one.
    [TestMethod]
    [DataRow(16, 8)]
    [DataRow(12, 4)]
    public void TryRead_SeveralMessages_ReadsEach(int header, int alignment)
    {
        ControlMessageLayout layout = new(header, alignment);
        byte[] control = new byte[layout.NumberSize + header + 1];
        layout.WriteNumber(control, 0, 50, 1);
        Span<byte> last = control.AsSpan(layout.NumberSize);
        BinaryPrimitives.WriteInt32LittleEndian(last, header + 1);
        last[header] = 0x2E;

        ReadOnlySpan<byte> left = control;

        Assert.IsTrue(layout.TryRead(ref left, out ControlMessage first));
        Assert.AreEqual(50, first.Type);
        Assert.IsTrue(layout.TryRead(ref left, out ControlMessage second));
        Assert.AreEqual(1, second.Data.Length);
        Assert.AreEqual((byte)0x2E, second.Data[0]);
        Assert.IsFalse(layout.TryRead(ref left, out _));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(15)]
    [DataRow(25)]
    [DataRow(-1)]
    [DataRow(int.MaxValue)]
    public void TryRead_ImpossibleLength_ReadsNothing(int length)
    {
        byte[] control = new byte[24];
        BinaryPrimitives.WriteInt32LittleEndian(control, length);

        ReadOnlySpan<byte> left = control;

        Assert.IsFalse(ControlMessageLayout.EightByte.TryRead(ref left, out _));
    }
}
