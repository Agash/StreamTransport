namespace Agash.StreamTransport.Media;

/// <summary>Whether a video output can be created.</summary>
public enum VideoOutputReadiness
{
    /// <summary>It can be created now.</summary>
    Ready,

    /// <summary>Something has to be set up, allowed or freed first; <see cref="VideoOutputReason"/> says what.</summary>
    NeedsSetup,

    /// <summary>It cannot be created on this system.</summary>
    NotPossible,
}
