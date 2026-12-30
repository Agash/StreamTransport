namespace Agash.StreamTransport.Stun;

/// <summary>
/// The security features a server announces in its nonce cookie (RFC 8489 sections 9.2 and 18.1), which a
/// client checks so they cannot be stripped on the way (section 9.2.1).
/// </summary>
/// <param name="PasswordAlgorithms">Bit 0: the server lists the password algorithms it takes.</param>
/// <param name="UsernameAnonymity">Bit 1: the request carries USERHASH in place of USERNAME.</param>
public readonly record struct StunSecurityFeatures(bool PasswordAlgorithms, bool UsernameAnonymity);
