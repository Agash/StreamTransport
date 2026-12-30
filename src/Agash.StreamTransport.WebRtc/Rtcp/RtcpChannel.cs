using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Rtp;
using Agash.StreamTransport.WebRtc.Sdp;
using Agash.StreamTransport.WebRtc.Srtp;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>
/// Sends control packets, protected, over the selected path. Feedback goes out alone where both sides agreed
/// on reduced-size RTCP (RFC 5506), otherwise behind an empty receiver report and the CNAME, which make it a
/// valid compound packet.
/// </summary>
/// <param name="secure">The keys.</param>
/// <param name="ice">The path.</param>
/// <param name="streams">This side's streams.</param>
/// <param name="cname">This side's canonical name.</param>
/// <param name="logger">Logging.</param>
internal sealed partial class RtcpChannel(
    DtlsSrtpTransport secure,
    IceSession ice,
    LocalStreams streams,
    string cname,
    ILogger logger
)
{
    // Room the receiver report and CNAME take in front of a feedback packet.
    private const int PrefixCapacity = 64;

    private volatile bool _reducedSize;

    /// <summary>
    /// Raised for each packet sent, with its length on the wire and how many sources report in it: feedback
    /// counts into the average RTCP size too (RFC 4585 section 3.5.4).
    /// </summary>
    public event Action<int, int>? Sent;

    /// <summary>Takes what an exchange agreed.</summary>
    /// <param name="agreement">The agreement.</param>
    public void Apply(SessionAgreement agreement) => _reducedSize = agreement.ReducedSizeRtcp;

    /// <summary>A feedback packet's buffer, begun with what has to precede it.</summary>
    /// <param name="capacity">The room the feedback takes.</param>
    /// <returns>The packet.</returns>
    public OutgoingRtcp BeginFeedback(int capacity)
    {
        var packet = new OutgoingRtcp(PrefixCapacity + capacity);
        if (!_reducedSize)
        {
            uint reporting = streams.ReportingSsrc;
            packet.Advance(new RtcpReceiverReport(reporting, []).Write(packet.Free));
            packet.Advance(RtcpSourceDescription.WriteCname(packet.Free, [reporting], cname));
        }

        return packet;
    }

    /// <summary>
    /// Protects and sends a packet, and returns its buffer once the send has ended, which over a relay's TCP
    /// connection may be later. A failure is logged, as the next report, request or loss says it again.
    /// </summary>
    /// <param name="packet">The packet.</param>
    /// <param name="kind">What it is, for the log.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    /// <param name="reportingSources">How many sources report in it.</param>
    /// <returns>Whether it went out.</returns>
    public async Task<bool> SendAsync(
        OutgoingRtcp packet,
        string kind,
        CancellationToken cancellationToken,
        int reportingSources = 1
    )
    {
        try
        {
            if (secure.Keys is not { } keys || ice.Agent is not { } agent)
            {
                return false;
            }

            int length = keys.ProtectRtcp(packet.Packet, packet.Length);
            Sent?.Invoke(length, reportingSources);
            await agent
                .SendInPlaceAsync(
                    packet.Buffer,
                    IceAgent.SendHeadroom,
                    length,
                    default,
                    cancellationToken
                )
                .ConfigureAwait(false);
            return true;
        }
        catch (Exception exception)
            when (exception is not OutOfMemoryException
                && !cancellationToken.IsCancellationRequested
            )
        {
            LogFailed(logger, exception, kind);
            return false;
        }
        finally
        {
            packet.Return();
        }
    }

    [LoggerMessage(
        EventId = 1157,
        Level = LogLevel.Debug,
        Message = "An RTCP packet could not be sent: {Kind}"
    )]
    private static partial void LogFailed(ILogger logger, Exception exception, string kind);
}
