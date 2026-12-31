using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Agash.StreamTransport.WebRtc.Ice.Sockets;

/// <summary>A handle to qWAVE, Windows' quality-of-service subsystem (qos2.h); closing it ends its flows.</summary>
[SupportedOSPlatform("windows")]
internal sealed partial class QosHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private const uint NonAdaptiveFlow = 0x00000002;
    private const int SetTrafficTypeOperation = 0;

    private QosHandle(nint handle)
        : base(ownsHandle: true) => SetHandle(handle);

    /// <summary>Opens the subsystem.</summary>
    /// <returns>The handle, or null when its service refuses.</returns>
    /// <exception cref="DllNotFoundException">Windows has no qWAVE.</exception>
    public static QosHandle? Open()
    {
        QosVersion version = new(1, 0);
        return CreateHandle(in version, out nint handle) ? new QosHandle(handle) : null;
    }

    /// <summary>Puts a socket's traffic to one destination into a flow of its own.</summary>
    /// <param name="socket">The socket.</param>
    /// <param name="destination">The destination.</param>
    /// <param name="trafficType">What the flow carries.</param>
    /// <param name="flow">The flow's number.</param>
    /// <returns>Whether the system made it.</returns>
    public bool TryAdd(Socket socket, IPEndPoint destination, int trafficType, out uint flow)
    {
        flow = 0;
        return AddSocketToFlow(
            this,
            socket.SafeHandle,
            destination.Serialize().Buffer.Span,
            trafficType,
            NonAdaptiveFlow,
            ref flow
        );
    }

    /// <summary>Changes what a flow carries.</summary>
    /// <param name="flow">The flow's number.</param>
    /// <param name="trafficType">What it carries now.</param>
    /// <returns>Whether the system took it.</returns>
    public bool SetTrafficType(uint flow, int trafficType) =>
        SetFlow(this, flow, SetTrafficTypeOperation, sizeof(int), in trafficType, 0, 0);

    /// <inheritdoc/>
    protected override bool ReleaseHandle() => CloseHandle(handle);

    /// <safety>The version is read and the handle written, each a variable of its size.</safety>
    [LibraryImport("qwave.dll", EntryPoint = "QOSCreateHandle")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static safe partial bool CreateHandle(in QosVersion version, out nint handle);

    /// <safety>Called once, by <see cref="ReleaseHandle"/>, with the handle the system gave.</safety>
    [LibraryImport("qwave.dll", EntryPoint = "QOSCloseHandle")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static safe partial bool CloseHandle(nint handle);

    /// <safety>The destination is a whole sockaddr, whose family says how long it is; both handles are kept open for the call.</safety>
    [LibraryImport("qwave.dll", EntryPoint = "QOSAddSocketToFlow")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static safe partial bool AddSocketToFlow(
        QosHandle handle,
        SafeSocketHandle socket,
        ReadOnlySpan<byte> destination,
        int trafficType,
        uint flags,
        ref uint flow
    );

    /// <safety>The value is as long as the size says: the one operation used takes an int. No overlapped structure is passed.</safety>
    [LibraryImport("qwave.dll", EntryPoint = "QOSSetFlow")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static safe partial bool SetFlow(
        QosHandle handle,
        uint flow,
        int operation,
        uint size,
        in int trafficType,
        uint flags,
        nint overlapped
    );

    // QOS_VERSION.
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct QosVersion(ushort Major, ushort Minor);
}
