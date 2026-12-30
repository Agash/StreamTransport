namespace Agash.StreamTransport.WebRtc.Ice.Sockets;

/// <summary>One control message.</summary>
/// <param name="level">The protocol level.</param>
/// <param name="type">Its type at that level.</param>
/// <param name="data">What it carries.</param>
internal readonly ref struct ControlMessage(int level, int type, ReadOnlySpan<byte> data)
{
    /// <summary>Gets the protocol level.</summary>
    public int Level { get; } = level;

    /// <summary>Gets its type at that level.</summary>
    public int Type { get; } = type;

    /// <summary>Gets what it carries.</summary>
    public ReadOnlySpan<byte> Data { get; } = data;
}
