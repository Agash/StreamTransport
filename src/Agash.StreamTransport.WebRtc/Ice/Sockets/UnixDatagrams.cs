#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body. TODO(dotnet/roslyn#85842): not needed from Roslyn 5.13 on.
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Agash.StreamTransport.WebRtc.Ice.Sockets;

/// <summary>
/// Linux and macOS: recvmsg and sendmsg with the whole traffic class in an IP_TOS or IPV6_TCLASS control message
/// (draft-ietf-tsvwg-udp-ecn section 4.2.1).
/// </summary>
/// <remarks>
/// A receive waits for the socket and for a pipe whose other end closes with this. Closing or shutting down a
/// UDP socket does not wake a receive everywhere: macOS leaves one on an unconnected socket waiting.
/// </remarks>
internal sealed partial class UnixDatagrams : NativeDatagrams
{
    // The traffic class and whatever else a stack adds; what does not fit is cut off.
    private const int ControlCapacity = 128;

    // EINTR and POLLIN, the same on both.
    private const int Interrupted = 4;
    private const short Readable = 1;

    // MSG_TRUNC: the datagram was larger than the buffer.
    private static readonly int _truncated = OperatingSystem.IsMacOS() ? 0x10 : 0x20;

    // MSG_DONTWAIT and EAGAIN.
    private static readonly int _doNotWait = OperatingSystem.IsMacOS() ? 0x80 : 0x40;
    private static readonly int _nothingYet = OperatingSystem.IsMacOS() ? 35 : 11;

    private readonly UnixTrafficClass _system;
    private readonly UnixTrafficClassNumbers _numbers;
    private readonly SafeFileHandle _ended;
    private readonly SafeFileHandle _open;

    /// <summary>Initializes a new instance of the <see cref="UnixDatagrams"/> class: the datagrams of a socket.</summary>
    /// <param name="socket">The socket.</param>
    /// <param name="system">How the system carries the traffic class.</param>
    public UnixDatagrams(Socket socket, UnixTrafficClass system)
        : base(socket)
    {
        _system = system;
        _numbers = Ipv6 ? system.Ipv6 : system.Ipv4;
        SafeFileHandle.CreateAnonymousPipe(out _ended, out _open);
    }

    /// <inheritdoc/>
    public override bool TryReceive(Span<byte> buffer, out ReceivedDatagram datagram)
    {
        while (!TryTake(buffer, out datagram))
        {
            int error = Marshal.GetLastPInvokeError();
            if (error != Interrupted && (error != _nothingYet || !WaitUntilReadable()))
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            // Closing the writing end wakes the wait on the other.
            _open.Dispose();
            _ended.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc/>
    protected override void ReportTrafficClass() =>
        SetOption(Socket, _numbers.Level, _numbers.Report, 1);

    /// <inheritdoc/>
    protected override void SendMarked(
        ReadOnlySpan<byte> payload,
        IPEndPoint destination,
        byte trafficClass
    )
    {
        Span<byte> name = stackalloc byte[NativeSocketAddress.MaximumLength];
        int nameLength = NativeSocketAddress.Write(name, destination, Ipv6);
        Span<byte> control = stackalloc byte[_system.Layout.NumberSize];
        _system.Layout.WriteNumber(control, _numbers.Level, _numbers.Value, trafficClass);

        // SAFETY: the message points at pinned buffers and gives each one's own length; the call only reads
        // them and keeps none.
        unsafe
        {
            fixed (byte* pPayload = payload)
            fixed (byte* pName = name)
            fixed (byte* pControl = control)
            {
                IoVector vector = new() { Base = pPayload, Length = (nuint)payload.Length };
                MessageHeader message = new()
                {
                    Name = pName,
                    NameLength = (uint)nameLength,
                    Vectors = &vector,
                    VectorCount = 1,
                    Control = pControl,
                    ControlLength = (uint)control.Length,
                };
                if (SendMessage(Socket.SafeHandle, &message, 0) < 0)
                {
                    throw new SocketException(Marshal.GetLastPInvokeError());
                }
            }
        }
    }

    /// <safety><paramref name="message"/> and every buffer it names are valid for the lengths it gives.</safety>
    [LibraryImport("libc", EntryPoint = "recvmsg", SetLastError = true)]
    private static unsafe partial nint ReceiveMessage(
        SafeSocketHandle socket,
        MessageHeader* message,
        int flags
    );

    /// <safety><paramref name="message"/> and every buffer it names are valid for the lengths it gives.</safety>
    [LibraryImport("libc", EntryPoint = "sendmsg", SetLastError = true)]
    private static unsafe partial nint SendMessage(
        SafeSocketHandle socket,
        MessageHeader* message,
        int flags
    );

    /// <safety><paramref name="entries"/> points at <paramref name="count"/> entries.</safety>
    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    private static unsafe partial int Poll(PollEntry* entries, nuint count, int milliseconds);

    // The datagram that is there, if one is.
    private bool TryTake(Span<byte> buffer, out ReceivedDatagram datagram)
    {
        Span<byte> name = stackalloc byte[NativeSocketAddress.MaximumLength];
        Span<byte> control = stackalloc byte[ControlCapacity];
        name.Clear();

        // SAFETY: the message points at pinned buffers and gives each one's own length, and the call keeps
        // none of them.
        unsafe
        {
            fixed (byte* pBuffer = buffer)
            fixed (byte* pName = name)
            fixed (byte* pControl = control)
            {
                IoVector vector = new() { Base = pBuffer, Length = (nuint)buffer.Length };
                MessageHeader message = new()
                {
                    Name = pName,
                    NameLength = (uint)name.Length,
                    Vectors = &vector,
                    VectorCount = 1,
                    Control = pControl,
                    ControlLength = (uint)control.Length,
                };
                nint received = ReceiveMessage(Socket.SafeHandle, &message, _doNotWait);
                if (received < 0)
                {
                    datagram = default;
                    return false;
                }

                int flags = OperatingSystem.IsMacOS() ? message.FlagsOnMacOS : message.FlagsOnLinux;
                int controlLength = Math.Min((int)message.ControlLength, control.Length);
                datagram = new ReceivedDatagram(
                    (flags & _truncated) == 0 ? (int)received : 0,
                    TrafficClassOf(control[..controlLength]),
                    Senders.Resolve(name)
                );
                return true;
            }
        }
    }

    // Waits for a datagram or an error to take; false when this is disposed.
    private bool WaitUntilReadable()
    {
        bool socketHeld = false;
        bool endedHeld = false;
        try
        {
            Socket.SafeHandle.DangerousAddRef(ref socketHeld);
            _ended.DangerousAddRef(ref endedHeld);
            Span<PollEntry> entries =
            [
                new()
                {
                    Descriptor = (int)Socket.SafeHandle.DangerousGetHandle(),
                    Events = Readable,
                },
                new() { Descriptor = (int)_ended.DangerousGetHandle(), Events = Readable },
            ];
            int ready;
            do
            {
                // SAFETY: the entries are pinned for the call, and both descriptors are held open.
                unsafe
                {
                    fixed (PollEntry* pEntries = entries)
                    {
                        ready = Poll(pEntries, (nuint)entries.Length, Timeout.Infinite);
                    }
                }
            } while (ready < 0 && Marshal.GetLastPInvokeError() == Interrupted);

            return ready > 0 && entries[1].Returned == 0;
        }
        finally
        {
            if (socketHeld)
            {
                Socket.SafeHandle.DangerousRelease();
            }

            if (endedHeld)
            {
                _ended.DangerousRelease();
            }
        }
    }

    private byte TrafficClassOf(ReadOnlySpan<byte> control)
    {
        while (_system.Layout.TryRead(ref control, out ControlMessage message))
        {
            if (_numbers.Matches(in message) && !message.Data.IsEmpty)
            {
                // A byte or an int, whose first byte it is.
                return message.Data[0];
            }
        }

        return 0;
    }

    // struct pollfd.
    [StructLayout(LayoutKind.Sequential)]
    private struct PollEntry
    {
        public int Descriptor;
        public short Events;
        public short Returned;
    }

    // struct iovec.
    [StructLayout(LayoutKind.Sequential)]
    private struct IoVector
    {
        public byte* Base;
        public nuint Length;
    }

    // struct msghdr on both systems. Linux counts the vectors and the control bytes in eight bytes, macOS in
    // four and has its flags in what is the upper half of Linux's control length: zero in either reading, as
    // the structure is little-endian and the counts are small.
    [StructLayout(LayoutKind.Sequential)]
    private struct MessageHeader
    {
        public byte* Name;
        public uint NameLength;
        public IoVector* Vectors;
        public nuint VectorCount;
        public byte* Control;
        public uint ControlLength;
        public int FlagsOnMacOS;
        public int FlagsOnLinux;
    }
}
