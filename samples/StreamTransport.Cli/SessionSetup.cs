using System.Collections.Immutable;
using Agash.StreamTransport;
using Agash.StreamTransport.Adaptation;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Ice;
using Agash.StreamTransport.WebRtc.Transport;

namespace StreamTransport.Cli;

/// <summary>The options that set up a session: a profile, and what differs from it.</summary>
internal static class SessionSetup
{
    /// <summary>Reads them.</summary>
    /// <param name="options">The command line's options.</param>
    /// <returns>The session's options.</returns>
    public static MediaSessionOptions Read(CommandOptions options)
    {
        var session = MediaSessionOptions.For(Profile(options));
        return session with
        {
            Transport = Transport(options, new WebRtcTransportOptions(session.Transport)),
            VideoCodecs = options.Codec("codec") is { } codec ? [codec] : session.VideoCodecs,

            // "none" lifts the cap, so the source's own rate is what is sent.
            MaxFrameRate = options.Choice("max-fps") is "none"
                ? null
                : options.Number("max-fps") ?? session.MaxFrameRate,
        };
    }

    private static MediaProfile Profile(CommandOptions options) =>
        options.Choice("profile") switch
        {
            null or "interactive" => MediaProfile.InteractiveP2P,
            "screen" => MediaProfile.ScreenShare,
            "irl" => MediaProfile.IrlContribution,
            "avatar" => MediaProfile.AvatarTransparent,
            var other => throw new FormatException($"No profile '{other}'."),
        };

    private static WebRtcTransportOptions Transport(
        CommandOptions options,
        WebRtcTransportOptions profile
    ) =>
        profile with
        {
            ForwardErrorCorrection = options.Switch("fec") ?? profile.ForwardErrorCorrection,
            RepairOverSecondPath = options.Switch("second-path") ?? profile.RepairOverSecondPath,
            PathFailover = options.Number("failover") is { } silent
                ? TimeSpan.FromMilliseconds(silent)
                : profile.PathFailover,
            RequestedPlayoutDelay = options.Times("playout-delay") is { } delay
                ? new PlayoutDelayRange(delay.Least, delay.Most)
                : profile.RequestedPlayoutDelay,
            LocalAddressPreferences = options.Text("address") is { } addresses
                ? [.. addresses.Split(',')]
                : [],
            Cryptex = options.Switch("cryptex") ?? true,
            EncryptHeaderExtensions = options.Switch("extension-encryption") ?? false,
            NetworkPriority = options.Named<NetworkPriority>("priority") ?? NetworkPriority.Medium,
            PathMtu = options.Switch("path-mtu") ?? true ? new PathMtuOptions() : null,
            IceServers = Turn(options) is { } turn ? [turn] : profile.IceServers,
            IceTransportPolicy = options.Named<IceTransportPolicy>("ice-policy")
                ?? IceTransportPolicy.All,
        };

    private static IceServer? Turn(CommandOptions options) =>
        options.Text("turn") is { } url
            ? new IceServer(
                [url],
                options.Text("turn-user") ?? throw new FormatException("--turn needs --turn-user."),
                options.Text("turn-password")
                    ?? throw new FormatException("--turn needs --turn-password.")
            )
            : null;
}
