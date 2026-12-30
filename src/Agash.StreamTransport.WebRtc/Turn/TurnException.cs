using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Stun;
using Agash.StreamTransport.WebRtc.Ice;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Turn;

/// <summary>A TURN server refused or did not answer a request.</summary>
public sealed class TurnException : Exception
{
    /// <summary>Creates the exception.</summary>
    public TurnException() { }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public TurnException(string message)
        : base(message) { }

    /// <summary>Creates the exception with a message and its cause.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public TurnException(string message, Exception innerException)
        : base(message, innerException) { }

    /// <summary>Creates the exception for a STUN error code.</summary>
    /// <param name="code">The STUN error code, or 0 when the server sent none.</param>
    /// <param name="message">What went wrong.</param>
    public TurnException(int code, string message)
        : base(message) => Code = code;

    /// <summary>The STUN error code (RFC 8489 section 14.8), or 0 when the server sent none.</summary>
    public int Code { get; }

    // The server a 300 (Try Alternate) pointed to, of the request's address family.
    internal IPEndPoint? AlternateServer { get; init; }
}
