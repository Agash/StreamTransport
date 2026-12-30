using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Net.Security;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Rtp;
using Dtls.Core;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Srtp;

/// <summary>
/// The secure transport over the ICE agent (RFC 5764): the DTLS association that keys SRTP, the one that
/// replaces it (RFC 8842), and the keys media runs on. A replacement's handshake runs on the restarted ICE
/// session's pair while the old association keeps carrying media; once it is done media moves to its keys, and
/// for a while the old ones still open what was sent under them.
/// </summary>
/// <param name="time">The clock.</param>
/// <param name="loggerFactory">Logging for the DTLS engine.</param>
/// <param name="logger">Logging.</param>
internal sealed partial class DtlsSrtpTransport(
    TimeProvider time,
    ILoggerFactory loggerFactory,
    ILogger logger
) : IAsyncDisposable
{
    // The largest plaintext of a record (RFC 9147 section 4, as RFC 9846 section 5.1).
    private const int MaximumPlaintext = 16 * 1024;

    // Whoever makes an association the transport's own takes it, and the close: an association that completes
    // after the close is let go of.
    private readonly Lock _gate = new();

    [SuppressMessage("Usage", "CA2213", Justification = "DisposeAsync disposes it.")]
    private DtlsConnection? _dtls;
    private IceDatagramTransport? _current;

    // The transport of the association replaced last: records of the previous ICE session go here and are
    // dropped.
    private IceDatagramTransport? _replaced;

    // The association a description asked for, whose handshake runs once the restarted ICE session has a pair.
    private PendingAssociation? _pending;

    // The association the peer closed last, which may be one already replaced.
    private DtlsConnection? _closedByPeer;
    private bool _closing;

    [SuppressMessage(
        "Usage",
        "CA2213",
        Justification = "ForgetKeys takes it out of the field and disposes it, once nothing arrives any more."
    )]
    private SrtpSession? _keys;

    // The replaced association's keys, and until when they still open what arrives.
    private SrtpSession? _previousKeys;
    private long _previousKeysUntil;

    [SuppressMessage(
        "Usage",
        "CA2213",
        Justification = "ForgetPreviousKeys disposes it, when it fires and when the transport closes."
    )]
    private ITimer? _previousKeysTimer;
    private bool _sendCryptex;
    private RtpExtensionIdSet _encryptedExtensions;

    /// <summary>Raised when a new association has replaced the old one and media runs on its keys.</summary>
    public event EventHandler<SrtpProtectionProfile>? Renewed;

    /// <summary>Raised when the peer closed the association media runs on.</summary>
    public event EventHandler? ClosedByPeer;

    /// <summary>Gets the keys media runs on; null before the first handshake is done and after the close.</summary>
    public SrtpSession? Keys => Volatile.Read(ref _keys);

    /// <summary>Runs the transport over an agent.</summary>
    /// <param name="agent">The agent.</param>
    public void Attach(IceAgent agent)
    {
        Volatile.Write(ref _current, new IceDatagramTransport(agent));
        agent.RestartCompleted += OnRestartCompleted;
    }

    /// <summary>
    /// Takes a DTLS datagram: the previous ICE session's sockets carry the association made before the
    /// restart, the restarted session's the one a pending replacement makes (RFC 8842 section 6).
    /// </summary>
    /// <param name="datagram">The datagram.</param>
    /// <param name="previousSession">Whether a socket of the ICE session before the restart received it.</param>
    public void Deliver(ReadOnlySpan<byte> datagram, bool previousSession)
    {
        IceDatagramTransport? transport = previousSession
            ? Volatile.Read(ref _replaced)
            : Volatile.Read(ref _pending)?.Transport;
        (transport ?? Volatile.Read(ref _current))?.Deliver(datagram);
    }

    /// <summary>What the agreed session means for the packets: the keys now and later ones apply it.</summary>
    /// <param name="sendCryptex">Whether packets leave with their header extensions encrypted by Cryptex.</param>
    /// <param name="encryptedExtensions">The extension elements RFC 6904 encrypts, both ways.</param>
    public void Configure(bool sendCryptex, RtpExtensionIdSet encryptedExtensions)
    {
        lock (_gate)
        {
            _sendCryptex = sendCryptex;
            _encryptedExtensions = encryptedExtensions;
            if (_keys is { } keys)
            {
                keys.SendCryptex = sendCryptex;
                keys.EncryptedExtensions = encryptedExtensions;
            }
        }
    }

    /// <summary>Makes the first association.</summary>
    /// <param name="parameters">What its handshake runs with.</param>
    /// <returns>The association; null when the transport was closed meanwhile.</returns>
    /// <exception cref="DtlsException">The handshake failed.</exception>
    [SuppressMessage(
        "Design",
        "CA1031",
        Justification = "Only while closing, which takes the transport from under the handshake: whatever that raised is the close itself."
    )]
    public async Task<DtlsConnection?> ConnectAsync(DtlsParameters parameters)
    {
        try
        {
            // ! Attached with the agent, which connected before the handshake starts.
            (DtlsConnection dtls, SrtpKeyingMaterial keying) = await HandshakeAsync(
                    Volatile.Read(ref _current)!,
                    parameters
                )
                .ConfigureAwait(false);
            if (!TryAdopt(dtls, keying, parameters.Role))
            {
                await dtls.DisposeAsync().ConfigureAwait(false);
                return null;
            }

            return dtls;
        }
        catch (Exception) when (Volatile.Read(ref _closing))
        {
            // Deliberately not logged: the close took the handshake's transport away.
            return null;
        }
    }

    /// <summary>
    /// Prepares the association that replaces the one that stands. Its records arrive on the restarted ICE
    /// session's sockets from now; they wait for its handshake, which starts once that session has a pair.
    /// </summary>
    /// <param name="agent">The agent.</param>
    /// <param name="parameters">What its handshake runs with.</param>
    public void Replace(IceAgent agent, DtlsParameters parameters) =>
        Volatile.Write(
            ref _pending,
            new PendingAssociation(new IceDatagramTransport(agent), parameters)
        );

    /// <summary>
    /// Opens a packet in place with the current keys, and in the overlap after a replacement with the replaced
    /// ones too. A failed attempt leaves the packet changed, so in the overlap the first goes on a copy.
    /// </summary>
    /// <param name="packet">The packet.</param>
    /// <param name="rtcp">Whether it is SRTCP.</param>
    /// <param name="length">The length of the opened packet.</param>
    /// <returns>Whether it opened.</returns>
    public bool TryUnprotect(Span<byte> packet, bool rtcp, out int length)
    {
        if (Keys is not { } current)
        {
            length = 0;
            return false;
        }

        SrtpSession? previous = Volatile.Read(ref _previousKeys);
        if (previous is null || time.GetTimestamp() >= Volatile.Read(ref _previousKeysUntil))
        {
            return Open(current, packet, rtcp, out length);
        }

        byte[] original = ArrayPool<byte>.Shared.Rent(packet.Length);
        try
        {
            packet.CopyTo(original);
            if (Open(current, packet, rtcp, out length))
            {
                return true;
            }

            original.AsSpan(0, packet.Length).CopyTo(packet);
            return Open(previous, packet, rtcp, out length);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(original);
        }
    }

    /// <summary>From here on no association is adopted.</summary>
    public void BeginClose()
    {
        lock (_gate)
        {
            _closing = true;
        }
    }

    /// <summary>
    /// Closes the association, whose close_notify still needs the ICE agent. The keys stay until
    /// <see cref="ForgetKeys"/>.
    /// </summary>
    /// <returns>A task that completes when it is closed.</returns>
    public async ValueTask DisposeAsync()
    {
        BeginClose();
        if (_dtls is { } dtls)
        {
            await dtls.DisposeAsync().ConfigureAwait(false);
        }

        Volatile.Read(ref _current)?.Complete();
        Volatile.Read(ref _pending)?.Transport.Complete();
        Volatile.Read(ref _replaced)?.Complete();
    }

    /// <summary>Disposes the keys, once the agent is gone: nothing arrives any more, and a send racing the close fails.</summary>
    public void ForgetKeys()
    {
        Interlocked.Exchange(ref _keys, value: null)?.Dispose();
        ForgetPreviousKeys();
    }

    private static bool Open(SrtpSession keys, Span<byte> packet, bool rtcp, out int length) =>
        rtcp
            ? keys.UnprotectRtcp(packet, packet.Length, out length)
            : keys.UnprotectRtp(packet, packet.Length, out length);

    [LoggerMessage(
        EventId = 1109,
        Level = LogLevel.Information,
        Message = "New DTLS association ({Protocol}, {Profile}); media moved to its keys"
    )]
    private static partial void LogRenewed(
        ILogger logger,
        DtlsProtocols protocol,
        SrtpProtectionProfile profile
    );

    [LoggerMessage(
        EventId = 1143,
        Level = LogLevel.Warning,
        Message = "The new DTLS association failed; media stays on the old one"
    )]
    private static partial void LogReplacementFailed(ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = 1214,
        Level = LogLevel.Information,
        Message = "The peer closed the DTLS association; the connection closes"
    )]
    private static partial void LogClosedByPeer(ILogger logger);

    [LoggerMessage(
        EventId = 1215,
        Level = LogLevel.Warning,
        Message = "The DTLS association broke; media goes on with its keys while ICE has the peer's consent"
    )]
    private static partial void LogBroken(ILogger logger, Exception exception);

    // The restarted ICE session has its pair: the new association's handshake starts on it.
    private void OnRestartCompleted(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref _pending) is { } pending && pending.TryStart())
        {
            _ = ReplaceAsync(pending);
        }
    }

    [SuppressMessage(
        "Design",
        "CA1031",
        Justification = "Whatever ended the handshake, the old association goes on and the failure is logged."
    )]
    private async Task ReplaceAsync(PendingAssociation pending)
    {
        try
        {
            (DtlsConnection dtls, SrtpKeyingMaterial keying) = await HandshakeAsync(
                    pending.Transport,
                    pending.Parameters
                )
                .ConfigureAwait(false);
            if (!TrySwitchTo(pending, dtls, keying))
            {
                await dtls.DisposeAsync().ConfigureAwait(false);
                return;
            }

            LogRenewed(logger, dtls.NegotiatedProtocol, keying.Profile);
            Renewed?.Invoke(this, keying.Profile);
        }
        catch (Exception) when (Volatile.Read(ref _closing))
        {
            // Deliberately not logged: the close took the handshake's transport away.
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The old association still carries media; the failed one is dropped and the peer can ask again.
            LogReplacementFailed(logger, exception);
            _ = Interlocked.CompareExchange(ref _pending, value: null, pending);
            pending.Transport.Complete();
            NoteIfPeerLeft();
        }
    }

    // The remote certificate is authenticated during the handshake by the fingerprint the peer signalled; a
    // description without one never reaches here, SdpReader rejects it.
    private async Task<(DtlsConnection Dtls, SrtpKeyingMaterial Keying)> HandshakeAsync(
        IceDatagramTransport transport,
        DtlsParameters parameters
    )
    {
        RemoteCertificateValidationCallback validate = DtlsFingerprint.CreateValidationCallback(
            parameters.RemoteFingerprints
        );
        DtlsConnection dtls =
            parameters.Role == DtlsRole.Client
                ? await DtlsConnection
                    .ConnectAsync(transport, ClientOptions(validate, parameters.Certificate))
                    .ConfigureAwait(false)
                : await DtlsConnection
                    .AcceptAsync(transport, ServerOptions(validate, parameters.Certificate))
                    .ConfigureAwait(false);
        if (dtls.SrtpKeyingMaterial is { } keying)
        {
            return (dtls, keying);
        }

        await dtls.DisposeAsync().ConfigureAwait(false);
        throw new DtlsException("The peer negotiated no SRTP protection profile.");
    }

    [SuppressMessage(
        "Reliability",
        "CA2000",
        Justification = "The keys stay in the field, and ForgetKeys disposes them."
    )]
    private bool TryAdopt(DtlsConnection dtls, SrtpKeyingMaterial keying, DtlsRole role)
    {
        lock (_gate)
        {
            if (_closing)
            {
                return false;
            }

            _dtls = dtls;
            Volatile.Write(ref _keys, KeysFrom(keying, role));
        }

        _ = FollowPeerCloseAsync(dtls);
        return true;
    }

    // Media moves to the new keys. The old association's transport goes quiet, so nothing more of it reaches
    // the network, and its keys stay to open what was sent under them for the restart's overlap.
    private bool TrySwitchTo(
        PendingAssociation pending,
        DtlsConnection dtls,
        SrtpKeyingMaterial keying
    )
    {
        DtlsConnection? replaced;
        lock (_gate)
        {
            if (_closing)
            {
                return false;
            }

            replaced = _dtls;
            _replaced?.Complete();
            _current?.Complete();
            Volatile.Write(ref _replaced, _current);
            Volatile.Write(ref _current, pending.Transport);
            _dtls = dtls;
            _previousKeys?.Dispose();
            Volatile.Write(
                ref _previousKeysUntil,
                time.GetTimestamp()
                    + (long)(IceAgent.RestartOverlap.TotalSeconds * time.TimestampFrequency)
            );
            Volatile.Write(
                ref _previousKeys,
                Interlocked.Exchange(ref _keys, KeysFrom(keying, pending.Parameters.Role))
            );
            _previousKeysTimer?.Dispose();
            // ! The state is the object the callback was registered with.
            _previousKeysTimer = time.CreateTimer(
                static state => ((DtlsSrtpTransport)state!).ForgetPreviousKeys(),
                this,
                IceAgent.RestartOverlap,
                Timeout.InfiniteTimeSpan
            );
            Volatile.Write(ref _pending, value: null);
        }

        if (replaced is not null)
        {
            _ = replaced.DisposeAsync().AsTask();
        }

        _ = FollowPeerCloseAsync(dtls);
        return true;
    }

    private void ForgetPreviousKeys()
    {
        lock (_gate)
        {
            _previousKeys?.Dispose();
            _previousKeys = null;
            _previousKeysTimer?.Dispose();
            _previousKeysTimer = null;
        }
    }

    // Reads an association until the peer closes it. WebRTC carries no application data here, SCTP not being
    // offered, so what arrives is read past.
    [SuppressMessage(
        "Design",
        "CA1031",
        Justification = "Runs beside the connection: what broke the association is logged and nobody awaits it."
    )]
    private async Task FollowPeerCloseAsync(DtlsConnection dtls)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(MaximumPlaintext);
        try
        {
            int read;
            do
            {
                read = await dtls.ReceiveAsync(buffer).ConfigureAwait(false);
            } while (read > 0);

            Volatile.Write(ref _closedByPeer, dtls);
            NoteIfPeerLeft();
        }
        catch (Exception) when (Volatile.Read(ref _closing) || _dtls != dtls)
        {
            // Deliberately not logged: this side closed the association or replaced it.
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // SRTP's keys outlive a broken association; ICE consent tells whether the peer is still there.
            LogBroken(logger, exception);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    // After close_notify the peer sends nothing more on the association (RFC 9846 section 6.1). A peer may
    // close the old association as soon as it has a new one (RFC 8842 section 5.5): while a replacement is
    // under way its outcome decides.
    private void NoteIfPeerLeft()
    {
        lock (_gate)
        {
            if (_closing || _pending is not null || _dtls is not { } dtls || dtls != _closedByPeer)
            {
                return;
            }
        }

        LogClosedByPeer(logger);
        ClosedByPeer?.Invoke(this, EventArgs.Empty);
    }

    private SrtpSession KeysFrom(SrtpKeyingMaterial keying, DtlsRole role) =>
        new(keying, role == DtlsRole.Client)
        {
            SendCryptex = _sendCryptex,
            EncryptedExtensions = _encryptedExtensions,
        };

    // ICE consent validates every path (RFC 7675), so DTLS needs no return routability check. No connection ID
    // either: records travel the ICE agent's selected pair, which ICE moves on its own, so the association is
    // never keyed to an address (RFC 9146 section 1's problem).
    private DtlsClientConnectionOptions ClientOptions(
        RemoteCertificateValidationCallback validate,
        RtcCertificate certificate
    ) =>
        new()
        {
            SrtpProtectionProfiles = [.. SrtpSession.Profiles],
            PeerAddressValidation = DtlsPeerAddressValidation.Application,
            LoggerFactory = loggerFactory,
            TimeProvider = time,
            ClientAuthenticationOptions = new SslClientAuthenticationOptions
            {
                ClientCertificates = [certificate.Certificate],
                RemoteCertificateValidationCallback = validate,
            },
        };

    // As the client's, and no cookie exchange: ICE connectivity checks have proven the peer owns its address.
    private DtlsServerConnectionOptions ServerOptions(
        RemoteCertificateValidationCallback validate,
        RtcCertificate certificate
    ) =>
        new()
        {
            SrtpProtectionProfiles = [.. SrtpSession.Profiles],
            PeerAddressValidation = DtlsPeerAddressValidation.Application,
            LoggerFactory = loggerFactory,
            TimeProvider = time,
            CookieExchange = false,
            ServerAuthenticationOptions = new SslServerAuthenticationOptions
            {
                ServerCertificate = certificate.Certificate,
                ClientCertificateRequired = true,
                RemoteCertificateValidationCallback = validate,
            },
        };

    // The new association before its handshake: the transport its records queue on, what it was agreed with,
    // and whether its handshake has started.
    private sealed class PendingAssociation(
        IceDatagramTransport transport,
        DtlsParameters parameters
    )
    {
        private int _started;

        public IceDatagramTransport Transport { get; } = transport;

        public DtlsParameters Parameters { get; } = parameters;

        public bool TryStart() => Interlocked.Exchange(ref _started, 1) == 0;
    }
}
