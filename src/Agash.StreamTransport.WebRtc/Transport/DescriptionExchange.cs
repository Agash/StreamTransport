using System.Globalization;
using Agash.StreamTransport.WebRtc.Sdp;
using Microsoft.Extensions.Logging;
using WebRtcIceCandidate = Agash.StreamTransport.WebRtc.Ice.IceCandidate;

namespace Agash.StreamTransport.WebRtc.Transport;

/// <summary>
/// Carries a connection's descriptions and candidates over the signaling channel, both ways: offers, answers, ICE
/// restarts and trickled candidates.
/// </summary>
internal sealed partial class DescriptionExchange : ISignalingReceiver
{
    // How long a description for a non-trickle peer waits for STUN and TURN servers to answer.
    private static readonly TimeSpan _gatherLimit = TimeSpan.FromSeconds(3);

    private readonly ISignalingChannel _signaling;
    private readonly PeerConnection _connection;
    private readonly ILogger _logger;
    private readonly LocalCandidateOutbox _candidates;

    // The media section that stands for the transport in the description sent last, which candidates name.
    private (string Mid, int Index) _transport = ("0", 0);

    /// <summary>Initializes a new instance of the <see cref="DescriptionExchange"/> class.</summary>
    /// <param name="signaling">The signaling channel.</param>
    /// <param name="connection">The connection.</param>
    /// <param name="logger">Logging.</param>
    public DescriptionExchange(
        ISignalingChannel signaling,
        PeerConnection connection,
        ILogger logger
    )
    {
        _signaling = signaling;
        _connection = connection;
        _logger = logger;
        _candidates = new LocalCandidateOutbox(candidate => _ = SendCandidateAsync(candidate));
        connection.LocalIceCandidate += (_, candidate) => _candidates.Add(candidate);
    }

    /// <summary>Raised when a description of the peer's could not be applied.</summary>
    public event EventHandler<Exception>? Failed;

    /// <summary>Offers the connection's media.</summary>
    /// <param name="cancellationToken">Cancels the offer.</param>
    /// <returns>A task that completes when the offer is sent.</returns>
    public Task OfferAsync(CancellationToken cancellationToken) =>
        SendDescriptionAsync(SdpKind.Offer, _connection.CreateOffer(), cancellationToken);

    /// <summary>
    /// Offers an ICE restart (RFC 9429 section 5.2.3.1): fresh credentials and candidates; the answer brings the
    /// peer's, and media carries on under the same DTLS-SRTP keys.
    /// </summary>
    /// <param name="cancellationToken">Cancels the offer.</param>
    /// <returns>A task that completes when the offer is sent.</returns>
    public Task RestartAsync(CancellationToken cancellationToken)
    {
        LogIceRestart();
        _candidates.Hold();
        return SendDescriptionAsync(SdpKind.Offer, _connection.RestartIce(), cancellationToken);
    }

    /// <summary>Offers an ICE restart; a failure is logged.</summary>
    /// <returns>A task that completes when the offer is sent or has failed.</returns>
    public async Task RestartAfterLossAsync()
    {
        try
        {
            await RestartAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogRestartFailed(exception);
        }
    }

    /// <inheritdoc/>
    public async ValueTask OnDescriptionAsync(
        SessionDescription description,
        CancellationToken cancellationToken = default
    )
    {
        if (!SdpReader.TryParse(description.Sdp, out SdpDescription? parsed))
        {
            LogUnparsableDescription(description.Kind);
            return;
        }

        bool offered = description.Kind == SdpKind.Offer;
        if (offered)
        {
            _candidates.Hold();
        }

        try
        {
            _connection.SetRemoteDescription(parsed, offered ? SdpType.Offer : SdpType.Answer);
            if (offered)
            {
                await SendDescriptionAsync(
                        SdpKind.Answer,
                        _connection.CreateAnswer(),
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogNotApplied(exception, description.Kind);
            _candidates.Release();
            Failed?.Invoke(this, exception);
        }
    }

    /// <inheritdoc/>
    public ValueTask OnCandidateAsync(
        IceCandidateInit candidate,
        CancellationToken cancellationToken = default
    )
    {
        if (string.IsNullOrEmpty(candidate.Candidate))
        {
            // The end of the peer's candidates (RFC 8838 section 14).
            _connection.EndRemoteIceCandidates();
        }
        else if (WebRtcIceCandidate.TryParse(candidate.Candidate, out WebRtcIceCandidate parsed))
        {
            _connection.AddRemoteIceCandidate(parsed);
        }
        else
        {
            LogUnparsableCandidate(candidate.Candidate);
        }

        return ValueTask.CompletedTask;
    }

    // One gathered after the description went out (an interface that came up mid-session) is sent on its own, and a
    // channel that cannot deliver it drops it.
    private async Task SendCandidateAsync(WebRtcIceCandidate candidate)
    {
        (string mid, int index) = _transport;
        try
        {
            await _signaling
                .SendCandidateAsync(new IceCandidateInit(candidate.ToSdp(), mid, index))
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Other candidates, or those gathered later, can still connect the session.
            LogCandidateSendFailed(exception);
        }
    }

    private async Task SendDescriptionAsync(
        SdpKind kind,
        SdpDescription description,
        CancellationToken cancellationToken
    )
    {
        if (!_signaling.SupportsTrickle)
        {
            // One description carries every candidate to a peer that takes no others.
            await _connection
                .WhenCandidatesGatheredAsync(_gatherLimit, cancellationToken)
                .ConfigureAwait(false);

            // One gathered while the description is built goes both ways, which the peer takes once.
            _candidates.Described();
            description = _connection.WithLocalCandidates(description);
        }

        // RFC 9429 section 3.5.2.1: a candidate names its media section by MID and by index; with BUNDLE that is the
        // tagged one, whose transport it is for.
        string tagged = description.TransportSection.Mid;
        _transport = (tagged, description.Media.ToList().FindIndex(m => m.Mid == tagged));
        await _signaling
            .SendDescriptionAsync(
                new SessionDescription(kind, SdpWriter.Write(description)),
                cancellationToken
            )
            .ConfigureAwait(false);
        LogDescriptionSent(kind);
        _candidates.Release();
    }

    [LoggerMessage(1163, LogLevel.Warning, "Discarded an unparsable remote {Kind}.")]
    private partial void LogUnparsableDescription(SdpKind kind);

    [LoggerMessage(1164, LogLevel.Error, "Applying the remote {Kind} failed.")]
    private partial void LogNotApplied(Exception exception, SdpKind kind);

    [LoggerMessage(
        1165,
        LogLevel.Debug,
        "Discarded an unparsable remote ICE candidate: {Candidate}."
    )]
    private partial void LogUnparsableCandidate(string candidate);

    [LoggerMessage(1166, LogLevel.Warning, "Sending a local ICE candidate failed.")]
    private partial void LogCandidateSendFailed(Exception exception);

    [LoggerMessage(1167, LogLevel.Debug, "Sent the local {Kind}.")]
    private partial void LogDescriptionSent(SdpKind kind);

    [LoggerMessage(1173, LogLevel.Information, "Restarting ICE: fresh credentials and candidates.")]
    private partial void LogIceRestart();

    [LoggerMessage(
        1174,
        LogLevel.Warning,
        "The ICE restart after a lost path could not be offered."
    )]
    private partial void LogRestartFailed(Exception exception);
}
