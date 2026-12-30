using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net.WebSockets;

namespace Agash.StreamTransport;

/// <summary>
/// A per-peer <see cref="ISignalingChannel"/> over a <see cref="RoomClient"/>: outbound SDP/ICE are
/// addressed to the remote peer; inbound messages are delivered by the room client routing on the
/// sender's id.
/// </summary>
internal sealed class PeerSignalingChannel(RoomClient room, PeerId peer) : ISignalingChannel
{
    private readonly Lock _gate = new();
    private readonly Queue<IceCandidateInit> _pendingIce = new();
    private Func<SessionDescription, Task>? _descriptionReceived;
    private Func<IceCandidateInit, Task>? _iceReceived;
    private SessionDescription? _pendingDescription;

    // The remote offer (or its ICE) can arrive before the media session attaches its handlers - the
    // publisher offers the moment the subscriber joins. Buffer until a handler subscribes, then flush, so
    // negotiation is independent of which side wires up first.
    public event Func<SessionDescription, Task>? DescriptionReceived
    {
        add
        {
            SessionDescription? flush;
            lock (_gate)
            {
                _descriptionReceived += value;
                flush = _pendingDescription;
                _pendingDescription = null;
            }

            if (flush is { } description && value is not null)
            {
                _ = value(description);
            }
        }
        remove
        {
            lock (_gate)
            {
                _descriptionReceived -= value;
            }
        }
    }

    public event Func<IceCandidateInit, Task>? IceCandidateReceived
    {
        add
        {
            IceCandidateInit[] flush;
            lock (_gate)
            {
                _iceReceived += value;
                flush = [.. _pendingIce];
                _pendingIce.Clear();
            }

            if (value is not null)
            {
                foreach (IceCandidateInit candidate in flush)
                {
                    _ = value(candidate);
                }
            }
        }
        remove
        {
            lock (_gate)
            {
                _iceReceived -= value;
            }
        }
    }

    public Task SendDescriptionAsync(
        SessionDescription description,
        CancellationToken cancellationToken = default
    ) =>
        room.SendToAsync(
                peer,
                new SdpMessage(description.Kind, description.Sdp, To: peer),
                cancellationToken
            )
            .AsTask();

    public Task SendCandidateAsync(
        IceCandidateInit candidate,
        CancellationToken cancellationToken = default
    ) =>
        room.SendToAsync(
                peer,
                new IceMessage(
                    candidate.Candidate,
                    candidate.SdpMid,
                    candidate.SdpMLineIndex,
                    To: peer
                ),
                cancellationToken
            )
            .AsTask();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    internal Task DispatchDescriptionAsync(SessionDescription description)
    {
        Func<SessionDescription, Task>? handler;
        lock (_gate)
        {
            handler = _descriptionReceived;
            if (handler is null)
            {
                _pendingDescription = description;
            }
        }

        return handler is null ? Task.CompletedTask : handler(description);
    }

    internal Task DispatchIceAsync(IceCandidateInit candidate)
    {
        Func<IceCandidateInit, Task>? handler;
        lock (_gate)
        {
            handler = _iceReceived;
            if (handler is null)
            {
                _pendingIce.Enqueue(candidate);
            }
        }

        return handler is null ? Task.CompletedTask : handler(candidate);
    }
}
