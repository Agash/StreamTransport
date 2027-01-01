using System.Text;
using Agash.StreamTransport.Stun;

namespace Agash.StreamTransport.WebRtc.Turn;

/// <summary>
/// The long-term credential state after a server's challenge (RFC 8489 section 9.2). It is replaced whole, so a request
/// never mixes a nonce with another realm's key.
/// </summary>
/// <param name="Key">The key, empty before a challenge.</param>
/// <param name="User">The USERNAME or USERHASH.</param>
/// <param name="Anonymous">Whether the user is sent as a hash.</param>
/// <param name="Realm">The realm.</param>
/// <param name="Nonce">The server's nonce.</param>
/// <param name="Algorithms">The server's PASSWORD-ALGORITHMS, empty when it sent none.</param>
/// <param name="Algorithm">The algorithm chosen.</param>
internal sealed record TurnCredentials(
    byte[] Key,
    byte[] User,
    bool Anonymous,
    byte[] Realm,
    byte[] Nonce,
    byte[] Algorithms,
    StunPasswordAlgorithm Algorithm
)
{
    /// <summary>The state before a challenge.</summary>
    public static readonly TurnCredentials None = new(
        [],
        [],
        Anonymous: false,
        [],
        [],
        [],
        StunPasswordAlgorithm.Md5
    );

    /// <summary>Gets a value indicating whether a server has challenged, so requests are authenticated.</summary>
    public bool IsKnown => Key.Length > 0;

    private bool Sha256 => Algorithms.Length > 0;

    /// <summary>The credentials that answer a challenge.</summary>
    /// <param name="server">The server, with the user's name and credential.</param>
    /// <param name="realm">The challenge's realm.</param>
    /// <param name="nonce">Its nonce.</param>
    /// <param name="algorithm">The algorithm chosen.</param>
    /// <param name="algorithms">The challenge's PASSWORD-ALGORITHMS.</param>
    /// <param name="anonymous">Whether to send the user as a hash.</param>
    /// <returns>The credentials.</returns>
    public static TurnCredentials For(
        TurnServer server,
        ReadOnlySpan<byte> realm,
        ReadOnlySpan<byte> nonce,
        StunPasswordAlgorithm algorithm,
        ReadOnlySpan<byte> algorithms,
        bool anonymous
    )
    {
        byte[] user;
        if (anonymous)
        {
            user = new byte[32];
            StunLongTermCredential.Userhash(server.Username, realm, user);
        }
        else
        {
            user = Encoding.UTF8.GetBytes(server.Username);
        }

        return new TurnCredentials(
            StunLongTermCredential.Key(algorithm, server.Username, realm, server.Credential),
            user,
            anonymous,
            realm.ToArray(),
            nonce.ToArray(),
            algorithms.ToArray(),
            algorithm
        );
    }

    /// <summary>The first algorithm on the server's list that this side supports (RFC 8489 section 9.2.5).</summary>
    /// <param name="algorithms">The PASSWORD-ALGORITHMS value.</param>
    /// <returns>The algorithm; null for none.</returns>
    public static StunPasswordAlgorithm? FirstSupported(ReadOnlySpan<byte> algorithms)
    {
        foreach (ushort algorithm in StunLongTermCredential.ReadAlgorithms(algorithms))
        {
            if (
                algorithm
                is (ushort)StunPasswordAlgorithm.Sha256
                    or (ushort)StunPasswordAlgorithm.Md5
            )
            {
                return (StunPasswordAlgorithm)algorithm;
            }
        }

        return null;
    }

    /// <summary>
    /// Adds USERNAME or USERHASH, REALM, NONCE, the server's PASSWORD-ALGORITHMS echoed with the chosen
    /// PASSWORD-ALGORITHM, then the integrity attribute (RFC 8489 sections 9.2.3.2 and 9.2.5). A server that listed
    /// algorithms gets MESSAGE-INTEGRITY-SHA256 only. Before a challenge it adds nothing.
    /// </summary>
    /// <param name="writer">The request.</param>
    public void Sign(ref StunMessageWriter writer)
    {
        if (!IsKnown)
        {
            return;
        }

        writer.AddAttribute(
            Anonymous ? StunAttributeType.Userhash : StunAttributeType.Username,
            User
        );
        writer.AddAttribute(StunAttributeType.Realm, Realm);
        writer.AddAttribute(StunAttributeType.Nonce, Nonce);
        if (!Sha256)
        {
            writer.AddMessageIntegrity(Key);
            return;
        }

        writer.AddAttribute(StunAttributeType.PasswordAlgorithms, Algorithms);
        Span<byte> algorithm = stackalloc byte[4];
        StunLongTermCredential.WriteAlgorithm(Algorithm, algorithm);
        writer.AddAttribute(StunAttributeType.PasswordAlgorithm, algorithm);
        writer.AddMessageIntegritySha256(Key);
    }

    /// <summary>Whether a response carries the integrity attribute the requests do, with the right value.</summary>
    /// <param name="message">The response.</param>
    /// <returns>Whether it is the server's.</returns>
    public bool Verify(StunMessageReader message) =>
        IsKnown
        && (
            Sha256 ? message.VerifyMessageIntegritySha256(Key) : message.VerifyMessageIntegrity(Key)
        );
}
