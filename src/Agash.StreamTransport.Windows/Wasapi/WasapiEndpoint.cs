namespace Agash.StreamTransport.Windows.Wasapi;

/// <summary>Which audio endpoint a WASAPI stream opens.</summary>
public enum WasapiEndpoint
{
    /// <summary>The default capture device, such as a microphone.</summary>
    DefaultCapture,

    /// <summary>What the default output device plays, captured as it leaves (loopback).</summary>
    DefaultOutputLoopback,

    /// <summary>The default output device, for rendering.</summary>
    DefaultOutput,
}
