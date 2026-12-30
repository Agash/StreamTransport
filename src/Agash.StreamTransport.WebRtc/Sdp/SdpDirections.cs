namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>What a direction says about each way.</summary>
internal static class SdpDirections
{
    extension(SdpDirection direction)
    {
        /// <summary>Gets a value indicating whether the side the direction describes sends.</summary>
        public bool Sends => direction is SdpDirection.SendRecv or SdpDirection.SendOnly;

        /// <summary>Gets a value indicating whether the side the direction describes receives.</summary>
        public bool Receives => direction is SdpDirection.SendRecv or SdpDirection.RecvOnly;

        /// <summary>
        /// The answer's direction: the offer's mirrored, then only what this side does (RFC 3264 section 6.1).
        /// </summary>
        /// <param name="local">What this side does.</param>
        /// <returns>The direction.</returns>
        public SdpDirection Answer(SdpDirection local) =>
            (direction.Receives && local.Sends, direction.Sends && local.Receives) switch
            {
                (true, true) => SdpDirection.SendRecv,
                (true, false) => SdpDirection.SendOnly,
                (false, true) => SdpDirection.RecvOnly,
                _ => SdpDirection.Inactive,
            };
    }
}
