using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Agash.StreamTransport.Stun;

namespace Agash.StreamTransport.WebRtc.Tests;

/// <summary>
/// A small TURN server on loopback for tests: long-term credential challenge, Allocate, Refresh,
/// CreatePermission, ChannelBind, Send and Data indications and ChannelData, over UDP, TCP and TLS. Each
/// allocation relays through its own UDP socket and enforces permissions, as a real server does.
/// </summary>
/// <summary>The long-term credential variant a <see cref="TestTurnServer"/> challenges with (RFC 8489 section 9.2).</summary>
public enum TurnSecurity
{
    /// <summary>MD5 keys and MESSAGE-INTEGRITY, with no nonce cookie.</summary>
    Classic,

    /// <summary>A nonce cookie with the password-algorithms bit and the list SHA-256, MD5.</summary>
    Sha256,

    /// <summary>As <see cref="Sha256"/>, with username anonymity: requests carry USERHASH.</summary>
    Sha256Anonymous,

    /// <summary>A cookie announcing password algorithms with the list missing, as after a bid-down.</summary>
    StrippedAlgorithms,

    /// <summary>A list of password algorithms with none the client supports.</summary>
    UnknownAlgorithm,
}
