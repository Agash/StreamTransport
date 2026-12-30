namespace Agash.StreamTransport.Media;

/// <summary>Makes video processors of one family.</summary>
public interface IVideoProcessorFactory
{
    /// <summary>Gets how strongly this family is preferred when several can do the job; higher wins.</summary>
    int Rank { get; }

    /// <summary>What a processor for a stream and a request would produce; null when it cannot.</summary>
    /// <param name="input">The frames it would be fed.</param>
    /// <param name="processing">What to turn them into.</param>
    /// <returns>The processor's information, or null.</returns>
    VideoProcessorInfo? QueryCapabilities(VideoStreamDescription input, VideoProcessing processing);

    /// <summary>Makes a processor.</summary>
    /// <param name="input">The frames it will be fed.</param>
    /// <param name="processing">What to turn them into.</param>
    /// <returns>The processor.</returns>
    IVideoProcessor Create(VideoStreamDescription input, VideoProcessing processing);
}
