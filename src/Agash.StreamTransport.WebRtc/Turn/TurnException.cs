using System.Net;

namespace Agash.StreamTransport.WebRtc.Turn;

/// <summary>A TURN server refused or did not answer a request.</summary>
public sealed class TurnException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="TurnException"/> class: creates the exception.</summary>
    public TurnException() { }

    /// <summary>Initializes a new instance of the <see cref="TurnException"/> class: creates the exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public TurnException(string message)
        : base(message) { }

    /// <summary>Initializes a new instance of the <see cref="TurnException"/> class: creates the exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public TurnException(string message, Exception innerException)
        : base(message, innerException) { }

    /// <summary>Initializes a new instance of the <see cref="TurnException"/> class: creates the exception for a STUN error code.</summary>
    /// <param name="code">The STUN error code, or 0 when the server sent none.</param>
    /// <param name="message">What went wrong.</param>
    public TurnException(int code, string message)
        : base(message) => Code = code;

    /// <summary>Gets the STUN error code (RFC 8489 section 14.8), or 0 when the server sent none.</summary>
    public int Code { get; }

    // The server a 300 (Try Alternate) pointed to, of the request's address family.
    internal IPEndPoint? AlternateServer { get; init; }
}
