#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body. TODO(dotnet/roslyn#85842): not needed from Roslyn 5.13 on.
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Agash.StreamTransport.Adaptation;

namespace Agash.StreamTransport.WebRtc.Ice.Sockets;

/// <summary>
/// Windows 10 build 20348 (Server 2022) and later: WSARecvMsg, which hands over the traffic class as a control
/// message, and WSASendMsg with it in an IP_TOS or IPV6_TCLASS one. A Windows that does not take a DSCP with a
/// datagram gets the ECN bits in an IP_ECN or IPV6_ECN message and the DSCP through <see cref="WindowsQosFlows"/>.
/// CE is the network's to set: Windows refuses to send it.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class WindowsDatagrams : NativeDatagrams
{
    private const int ControlCapacity = 64;
    private const byte EcnBits = 0x03;

    // ws2ipdef.h: IP_ECN, IP_RECVECN, IPV6_ECN and IPV6_RECVECN are all 50; IP_RECVTOS and IPV6_RECVTCLASS 40,
    // which deliver IP_TOS (3) and IPV6_TCLASS (39). The latter two also send one.
    private const int Ecn = 50;
    private const int ReceiveTrafficClass = 40;
    private const int IpTrafficClass = 3;
    private const int Ipv6TrafficClass = 39;

    // ws2def.h and mswsock.h.
    private const int GetExtensionFunction = unchecked((int)0xC8000006);
    private const int UdpConnectionReset = unchecked((int)0x9800000C);
    private const int MessageTooLarge = 10040;
    private const int SocketError = -1;

    // WSAID_WSARECVMSG.
    private static readonly Guid _receiveMessageId = new(
        0xF689D7C8,
        0x6F1F,
        0x436B,
        0x8A,
        0x53,
        0xE5,
        0x4F,
        0xE3,
        0x51,
        0xC3,
        0x22
    );

    // Whether a datagram takes its whole traffic class. Asked of an IPv6 socket: an IPv4 one accepts the option
    // and ignores it where the system does not support it.
    private static readonly Lazy<bool> _marksDatagrams = new(static () =>
    {
        if (!Socket.OSSupportsIPv6)
        {
            return false;
        }

        try
        {
            using Socket socket = new(
                AddressFamily.InterNetworkV6,
                SocketType.Dgram,
                ProtocolType.Udp
            );
            SetOption(
                socket,
                Ipv6Level,
                Ipv6TrafficClass,
                new IpMarking(DiffServCodepoint.LowerEffort, EcnCodepoint.NotEct).Value
            );
            return true;
        }
        catch (SocketException)
        {
            // Deliberately not logged: the refusal is the answer.
            return false;
        }
    });

    private readonly WindowsQosFlows? _flows = MarksDatagrams ? null : new();

    // WSARecvMsg is not exported: a socket is asked for it.
    private readonly nint _receiveMessage;

    /// <summary>Initializes a new instance of the <see cref="WindowsDatagrams"/> class: the datagrams of a socket.</summary>
    /// <param name="socket">The socket.</param>
    public WindowsDatagrams(Socket socket)
        : base(socket)
    {
        // An ICMP port-unreachable otherwise fails the next receive with WSAECONNRESET, which ICE's checks of
        // dead candidates provoke all the time.
        _ = socket.IOControl(UdpConnectionReset, new byte[sizeof(int)], optionOutValue: null);

        byte[] function = new byte[nint.Size];
        _ = socket.IOControl(GetExtensionFunction, _receiveMessageId.ToByteArray(), function);
        _receiveMessage = (nint)BitConverter.ToInt64(function);
    }

    /// <summary>Gets a value indicating whether this Windows takes a DSCP with a datagram.</summary>
    public static bool MarksDatagrams => _marksDatagrams.Value;

    /// <inheritdoc/>
    public override bool TryReceive(Span<byte> buffer, out ReceivedDatagram datagram)
    {
        Span<byte> name = stackalloc byte[NativeSocketAddress.MaximumLength];
        Span<byte> control = stackalloc byte[ControlCapacity];
        name.Clear();

        SafeSocketHandle handle = Socket.SafeHandle;
        bool held = false;
        try
        {
            handle.DangerousAddRef(ref held);

            // SAFETY: the message points at pinned buffers and gives each one's own length, and the call, which
            // is not overlapped, keeps none of them. The function came from this socket's provider, and the
            // handle is held.
            unsafe
            {
                fixed (byte* pBuffer = buffer)
                fixed (byte* pName = name)
                fixed (byte* pControl = control)
                {
                    SocketBuffer data = new() { Length = (uint)buffer.Length, Bytes = pBuffer };
                    SocketMessage message = new()
                    {
                        Name = pName,
                        NameLength = name.Length,
                        Buffers = &data,
                        BufferCount = 1,
                        Control = new() { Length = (uint)control.Length, Bytes = pControl },
                    };
                    var receive = (delegate* unmanaged[Stdcall]<
                        nint,
                        SocketMessage*,
                        uint*,
                        void*,
                        void*,
                        int>)_receiveMessage;
                    uint received;
                    if (
                        receive(handle.DangerousGetHandle(), &message, &received, null, null)
                        == SocketError
                    )
                    {
                        datagram = default;
                        if (Marshal.GetLastSystemError() != MessageTooLarge)
                        {
                            return false;
                        }

                        received = 0;
                    }

                    int controlLength = Math.Min((int)message.Control.Length, control.Length);
                    datagram = new ReceivedDatagram(
                        (int)received,
                        TrafficClassOf(control[..controlLength]),
                        Senders.Resolve(name)
                    );
                    return true;
                }
            }
        }
        finally
        {
            if (held)
            {
                handle.DangerousRelease();
            }
        }
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _flows?.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc/>
    protected override void ReportTrafficClass()
    {
        // The whole traffic class where the system gives it, else the ECN bits alone.
        int level = Ipv6 ? Ipv6Level : IpLevel;
        try
        {
            SetOption(Socket, level, ReceiveTrafficClass, 1);
        }
        catch (SocketException)
        {
            // Deliberately not logged: the older option below gives what this socket needs.
            SetOption(Socket, level, Ecn, 1);
        }
    }

    /// <inheritdoc/>
    protected override void SendMarked(
        ReadOnlySpan<byte> payload,
        IPEndPoint destination,
        byte trafficClass
    )
    {
        int type = Ipv6 ? Ipv6TrafficClass : IpTrafficClass;
        if (_flows is { } flows)
        {
            flows.Mark(Socket, destination, IpMarking.FromTrafficClass(trafficClass).DiffServ);
            type = Ecn;
            trafficClass &= EcnBits;
            if (trafficClass == 0)
            {
                SendUnmarked(payload, destination);
                return;
            }
        }

        Span<byte> name = stackalloc byte[NativeSocketAddress.MaximumLength];
        int nameLength = NativeSocketAddress.Write(name, destination, Ipv6);
        Span<byte> control = stackalloc byte[ControlMessageLayout.EightByte.NumberSize];
        ControlMessageLayout.EightByte.WriteNumber(
            control,
            Ipv6 ? Ipv6Level : IpLevel,
            type,
            trafficClass
        );

        // SAFETY: the message points at pinned buffers and gives each one's own length; the call, which is not
        // overlapped, only reads them and keeps none.
        unsafe
        {
            fixed (byte* pPayload = payload)
            fixed (byte* pName = name)
            fixed (byte* pControl = control)
            {
                SocketBuffer data = new() { Length = (uint)payload.Length, Bytes = pPayload };
                SocketMessage message = new()
                {
                    Name = pName,
                    NameLength = nameLength,
                    Buffers = &data,
                    BufferCount = 1,
                    Control = new() { Length = (uint)control.Length, Bytes = pControl },
                };
                if (
                    SendMessage(
                        Socket.SafeHandle,
                        &message,
                        0,
                        out _,
                        overlapped: null,
                        completion: null
                    ) == SocketError
                )
                {
                    throw new SocketException(Marshal.GetLastPInvokeError());
                }
            }
        }
    }

    // A dual-stack socket reports an IPv4 datagram at the IPv4 level, so either level's class is taken.
    private static byte TrafficClassOf(ReadOnlySpan<byte> control)
    {
        while (ControlMessageLayout.EightByte.TryRead(ref control, out ControlMessage message))
        {
            if (message.Data.IsEmpty)
            {
                continue;
            }

            switch (message.Level, message.Type)
            {
                case (IpLevel, IpTrafficClass) or (Ipv6Level, Ipv6TrafficClass):
                    return message.Data[0];
                case (IpLevel or Ipv6Level, Ecn):
                    return (byte)(message.Data[0] & EcnBits);
                default:
                    continue;
            }
        }

        return 0;
    }

    /// <safety>
    /// <paramref name="message"/> and every buffer it names are valid for the lengths it gives, for as long as an
    /// overlapped call runs.
    /// </safety>
    [LibraryImport("ws2_32", EntryPoint = "WSASendMsg", SetLastError = true)]
    private static unsafe partial int SendMessage(
        SafeSocketHandle socket,
        SocketMessage* message,
        uint flags,
        out uint sent,
        void* overlapped,
        void* completion
    );

    // WSABUF.
    [StructLayout(LayoutKind.Sequential)]
    private struct SocketBuffer
    {
        public uint Length;
        public byte* Bytes;
    }

    // WSAMSG.
    [StructLayout(LayoutKind.Sequential)]
    private struct SocketMessage
    {
        public byte* Name;
        public int NameLength;
        public SocketBuffer* Buffers;
        public uint BufferCount;
        public SocketBuffer Control;
        public uint Flags;
    }
}
