using System.Runtime.InteropServices;

namespace Agash.StreamTransport.WebRtc.Ice.Sockets;

/// <summary>
/// The numbers of the options and control messages a Unix system carries the traffic class with, for one
/// address family.
/// </summary>
/// <param name="Level">The protocol level.</param>
/// <param name="Value">The message that carries it: IP_TOS or IPV6_TCLASS.</param>
/// <param name="Report">The option that asks for it: IP_RECVTOS or IPV6_RECVTCLASS.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct UnixTrafficClassNumbers(int Level, int Value, int Report)
{
    /// <summary>
    /// Whether a control message carries the traffic class: under the value's number, as Linux delivers it, or
    /// under the option's, as macOS does.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <returns>Whether it does.</returns>
    public bool Matches(in ControlMessage message) =>
        message.Level == Level && (message.Type == Value || message.Type == Report);
}
