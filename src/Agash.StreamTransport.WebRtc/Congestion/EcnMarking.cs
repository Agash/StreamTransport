using Agash.StreamTransport.Adaptation;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Congestion;

/// <summary>
/// ECN for RTP (RFC 6679, with RFC 8888 section 7's congestion feedback in place of ECN feedback packets): marked
/// only on media and only once both sides agreed, validated on the path before all media is marked and checked for
/// as long as it is, and tested again when ICE moves to another path. The codepoint is ECT(1) when the peer asked
/// for it and the controller answers scalably, ECT(0) otherwise (RFC 6679 section 7.3.1, RFC 9331 section 4.3).
/// Not thread-safe: <see cref="CongestionControl"/> calls it with the controller.
/// </summary>
internal sealed partial class EcnMarking
{
    private readonly ICongestionController _controller;
    private readonly ILogger _logger;
    private readonly EcnValidator _validator = new();
    private EcnCodepoint _agreed;

    public EcnMarking(ICongestionController controller, ILogger logger)
    {
        _controller = controller;
        _logger = logger;
        _validator.StateChanged += OnStateChanged;
    }

    /// <summary>Raised when the path's validation state changes.</summary>
    public event EventHandler<EcnState>? StateChanged;

    /// <summary>Gets where the path's ECN support stands.</summary>
    public EcnState State => _validator.State;

    /// <summary>Starts or stops marking as an exchange agreed it.</summary>
    /// <param name="codepoint">The codepoint; <see cref="EcnCodepoint.NotEct"/> for no marking.</param>
    public void Agree(EcnCodepoint codepoint)
    {
        _agreed = codepoint;
        if (codepoint == EcnCodepoint.NotEct)
        {
            _validator.Disable();
        }
        else
        {
            _validator.Start();
        }

        _controller.UseEcn(codepoint);
    }

    /// <summary>Tests the path anew: one media moved to may not carry what the last did.</summary>
    public void OnPathChanged()
    {
        if (_agreed != EcnCodepoint.NotEct)
        {
            _validator.Start();
        }
    }

    /// <summary>The codepoint a packet carries.</summary>
    /// <param name="packetId">The packet's number.</param>
    /// <param name="now">The time.</param>
    /// <returns>The codepoint.</returns>
    public EcnCodepoint MarkFor(long packetId, TimeSpan now)
    {
        if (_agreed == EcnCodepoint.NotEct)
        {
            return EcnCodepoint.NotEct;
        }

        bool scalable = _agreed == EcnCodepoint.Ect1 && _controller.Ecn == EcnCodepoint.Ect1;
        return _validator.MarkFor(packetId, scalable ? EcnCodepoint.Ect1 : EcnCodepoint.Ect0, now);
    }

    /// <summary>Checks what became of marked packets.</summary>
    /// <param name="observations">The resolved packets.</param>
    /// <param name="now">The time.</param>
    public void Observe(ReadOnlySpan<PacketObservation> observations, TimeSpan now)
    {
        if (_agreed != EcnCodepoint.NotEct)
        {
            _validator.OnFeedback(observations, now);
        }
    }

    [LoggerMessage(
        EventId = 1212,
        Level = LogLevel.Debug,
        Message = "ECN on this path: {State} (RFC 6679 section 7.2)"
    )]
    private static partial void LogState(ILogger logger, EcnState state);

    private void OnStateChanged(object? sender, EcnState state)
    {
        _controller.UseEcn(
            state is EcnState.Testing or EcnState.Capable ? _agreed : EcnCodepoint.NotEct
        );
        LogState(_logger, state);
        StateChanged?.Invoke(this, state);
    }
}
