using System.Buffers.Binary;
using System.ComponentModel;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Net;

/// <summary>
/// Linux' and macOS' announcements that an interface or an address came or went, read from the kernel's socket.
/// </summary>
internal sealed partial class UnixAddressChanges : IDisposable
{
    // SOCK_RAW is 3 on both.
    private const int RawSocket = 3;

    private readonly Action _changed;
    private readonly ILogger _logger;
    private readonly Socket _announcements;

    /// <summary>Initializes a new instance of the <see cref="UnixAddressChanges"/> class: it listens until it is disposed.</summary>
    /// <param name="changed">Called after each change, one call at a time.</param>
    /// <param name="logger">The logging.</param>
    /// <exception cref="Win32Exception">The system refuses the socket.</exception>
    public UnixAddressChanges(Action changed, ILogger logger)
    {
        _changed = changed;
        _logger = logger;
        _announcements = OperatingSystem.IsMacOS() ? OpenKernelEvents() : OpenNetlink();
        _ = ReadAsync(_announcements);
    }

    /// <inheritdoc/>
    public void Dispose() => _announcements.Dispose();

    // rtnetlink(7): the groups of links and of the addresses of both families.
    private static Socket OpenNetlink()
    {
        const ushort Netlink = 16; // AF_NETLINK
        const int CloseOnExec = 0x80000; // SOCK_CLOEXEC
        const uint Groups = 0x1 | 0x10 | 0x100; // RTMGRP_LINK, RTMGRP_IPV4_IFADDR, RTMGRP_IPV6_IFADDR
        Socket socket = Open(Netlink, RawSocket | CloseOnExec, protocol: 0);

        // struct sockaddr_nl: family, padding, port id (0 lets the kernel choose), groups.
        Span<byte> address = stackalloc byte[12];
        address.Clear();
        _ = BitConverter.TryWriteBytes(address, Netlink);
        _ = BitConverter.TryWriteBytes(address[8..], Groups);
        return Bind(socket.SafeHandle, address, address.Length) == 0
            ? socket
            : throw Refused(socket);
    }

    // The kernel event socket (sys/kern_event.h). The routing socket names a new IPv6 address too, but not the end of
    // its duplicate address detection, before which it cannot be used.
    // It delivers nothing until a filter is set.
    private static Socket OpenKernelEvents()
    {
        const nuint SetFilter = 0x800C6502; // SIOCSKEVFILT
        Socket socket = Open(family: 32, RawSocket, protocol: 1); // PF_SYSTEM, SYSPROTO_EVENT
        KernelEventFilter network = new(Vendor: 1, Class: 1, Subclass: 0); // Apple, network, any

        // ioctl is variadic, and Apple's arm64 convention passes variadic arguments on the stack: six values fill the
        // registers that are left.
        int result =
            RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? Control(socket.SafeHandle, SetFilter, 0, 0, 0, 0, 0, 0, in network)
                : Control(socket.SafeHandle, SetFilter, in network);
        return result == 0 ? socket : throw Refused(socket);
    }

    // The error of the call that just failed on a socket nobody gets.
    private static Win32Exception Refused(Socket socket)
    {
        Win32Exception refused = new(Marshal.GetLastPInvokeError());
        socket.Dispose();
        return refused;
    }

    private static Socket Open(int family, int type, int protocol)
    {
        int descriptor = CreateSocket(family, type, protocol);
        return descriptor < 0
            ? throw new Win32Exception(Marshal.GetLastPInvokeError())
            : new Socket(new SafeSocketHandle(descriptor, ownsHandle: true));
    }

    // struct kern_event_msg: size, vendor, class, subclass, id, code. Of Apple's network events (net/net_kev.h), those of
    // IPv4 and IPv6 addresses and a link that goes down or up.
    private static bool IsAnnouncement(ReadOnlySpan<byte> message)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return true;
        }

        return message.Length >= 24
            && (Field(message, 1), Field(message, 2), Field(message, 3), Field(message, 5))
                is
                    (1, 1, 1 or 6, _)
                    or
                    (1, 1, 2, 12 or 13);

        static int Field(ReadOnlySpan<byte> message, int index) =>
            BinaryPrimitives.ReadInt32LittleEndian(message[(index * 4)..]);
    }

    /// <safety>Takes numbers and returns a new descriptor.</safety>
    [LibraryImport("libc", EntryPoint = "socket", SetLastError = true)]
    private static safe partial int CreateSocket(int family, int type, int protocol);

    /// <safety>The address is only read, and callers pass the length of its span.</safety>
    [LibraryImport("libc", EntryPoint = "bind", SetLastError = true)]
    private static safe partial int Bind(
        SafeSocketHandle socket,
        ReadOnlySpan<byte> address,
        int length
    );

    /// <safety>The request used reads one filter of this layout.</safety>
    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static safe partial int Control(
        SafeSocketHandle socket,
        nuint request,
        in KernelEventFilter filter
    );

    /// <safety>The request used reads one filter of this layout.</safety>
    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static safe partial int Control(
        SafeSocketHandle socket,
        nuint request,
        nint register2,
        nint register3,
        nint register4,
        nint register5,
        nint register6,
        nint register7,
        in KernelEventFilter filter
    );

    [LoggerMessage(
        1219,
        LogLevel.Warning,
        "Network changes are no longer heard; a connection recovers once its path stops answering."
    )]
    private static partial void LogEnded(ILogger logger, Exception exception);

    private async Task ReadAsync(Socket announcements)
    {
        byte[] buffer = new byte[8192];
        while (true)
        {
            try
            {
                int length = await announcements.ReceiveAsync(buffer).ConfigureAwait(false);
                if (!IsAnnouncement(buffer.AsSpan(0, length)))
                {
                    continue;
                }
            }
            catch (SocketException lost)
                when (lost.SocketErrorCode == SocketError.NoBufferSpaceAvailable)
            {
                // Deliberately not logged: more changes than the socket holds are a change like one.
            }
            catch (Exception ended)
                when (ended
                        is ObjectDisposedException
                            or SocketException { SocketErrorCode: SocketError.OperationAborted }
                )
            {
                // Deliberately not logged: disposing the socket is how this ends.
                return;
            }
            catch (SocketException exception)
            {
                LogEnded(_logger, exception);
                return;
            }

            _changed();
        }
    }

    // struct kev_request.
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct KernelEventFilter(uint Vendor, uint Class, uint Subclass);
}
