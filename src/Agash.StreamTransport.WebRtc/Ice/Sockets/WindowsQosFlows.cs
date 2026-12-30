using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using Agash.StreamTransport.Adaptation;

namespace Agash.StreamTransport.WebRtc.Ice.Sockets;

/// <summary>
/// DSCP marking through qWAVE (qos2.h), for a Windows that takes none with a datagram. A socket's traffic to one
/// destination is a flow with a traffic type, which the system marks with its DSCP: video makes the
/// flow audio-video, audio alone voice, lower effort background. Setting an exact DSCP needs the
/// Administrators or Network Configuration Operators group, so the traffic type is what this uses. A flow
/// the system refuses (no qWAVE service, a policy) stays unmarked: marking is advice to the network.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsQosFlows : IDisposable
{
    // qos2.h.
    private const int TrafficTypeBestEffort = 0;
    private const int TrafficTypeBackground = 1;
    private const int TrafficTypeAudioVideo = 3;
    private const int TrafficTypeVoice = 4;

    private readonly Lock _gate = new();
    private readonly Dictionary<IPEndPoint, Flow> _flows = [];
    private QosHandle? _handle;
    private bool _unavailable;

    /// <summary>Marks the socket's flow to a destination for a packet's DSCP, creating or raising it.</summary>
    /// <param name="socket">The socket.</param>
    /// <param name="destination">Where the packet goes.</param>
    /// <param name="dscp">Its DSCP.</param>
    public void Mark(Socket socket, IPEndPoint destination, DiffServCodepoint dscp)
    {
        int type = TypeFor(dscp);
        lock (_gate)
        {
            if (_unavailable)
            {
                return;
            }

            if (_flows.TryGetValue(destination, out Flow? flow))
            {
                // Video outranks audio in one flow: EF for video would be dropped as excess (RFC 8837).
                if (
                    flow.Failed
                    || flow.Type == type
                    || flow.Type == TrafficTypeAudioVideo
                    || type == TrafficTypeBestEffort
                )
                {
                    return;
                }

                if (Open() is { } open && open.SetTrafficType(flow.Id, type))
                {
                    flow.Type = type;
                }

                return;
            }

            if (type == TrafficTypeBestEffort || Open() is not { } handle)
            {
                return;
            }

            // Deliberately not logged per packet: an unmarked flow still carries the media, and the refusal
            // is the system's policy, the same for every flow.
            bool added = handle.TryAdd(socket, destination, type, out uint id);
            _flows[destination] = new Flow(id, type, !added);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_gate)
        {
            _handle?.Dispose();
            _handle = null;
            _unavailable = true;
            _flows.Clear();
        }
    }

    private static int TypeFor(DiffServCodepoint dscp) =>
        dscp switch
        {
            DiffServCodepoint.Expedited => TrafficTypeVoice,
            DiffServCodepoint.Af41 or DiffServCodepoint.Af42 or DiffServCodepoint.Af43 =>
                TrafficTypeAudioVideo,
            DiffServCodepoint.LowerEffort => TrafficTypeBackground,
            _ => TrafficTypeBestEffort,
        };

    private QosHandle? Open()
    {
        if (_handle is null && !_unavailable)
        {
            try
            {
                _handle = QosHandle.Open();
            }
            catch (DllNotFoundException)
            {
                // Deliberately not logged: Windows Server without the qWAVE feature has no qwave.dll; media
                // is sent unmarked, as on a network that bleaches the field.
            }

            _unavailable = _handle is null;
        }

        return _handle;
    }

    private sealed class Flow(uint id, int type, bool failed)
    {
        public uint Id { get; } = id;

        public int Type { get; set; } = type;

        public bool Failed { get; } = failed;
    }
}
