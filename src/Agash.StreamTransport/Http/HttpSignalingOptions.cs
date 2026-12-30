using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport.Http;

/// <summary>How a WHIP or WHEP client reaches its server.</summary>
public sealed record HttpSignalingOptions
{
    /// <summary>The bearer token the server asks for, if any (RFC 9725 section 4.5).</summary>
    public string? BearerToken { get; init; }

    /// <summary>
    /// The client to send requests with; a new one when null, which follows redirects itself so the bearer
    /// token goes to the server a redirect names. A client of your own should not follow them automatically:
    /// .NET drops the Authorization header on a redirect to another host.
    /// </summary>
    public HttpClient? HttpClient { get; init; }

    /// <summary>How long the server may take to answer.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>The clock the timeouts run on; the system's when null.</summary>
    public TimeProvider? TimeProvider { get; init; }

    /// <summary>
    /// Lets the endpoint, the URLs a redirect names and the session's resource use plain <c>http</c> on a
    /// host other than this machine's loopback. RFC 9725 section 7 requires HTTPS: the exchange carries the
    /// ICE password, the bearer token and the server's TURN credentials. For a test server on a trusted
    /// network only.
    /// </summary>
    public bool AllowInsecureHttp { get; init; }
}
