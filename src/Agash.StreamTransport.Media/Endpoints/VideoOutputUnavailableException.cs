namespace Agash.StreamTransport.Media;

/// <summary>A video output that could not be created for a reason its provider knows.</summary>
public sealed class VideoOutputUnavailableException : InvalidOperationException
{
    /// <summary>Initializes a new instance of the <see cref="VideoOutputUnavailableException"/> class.</summary>
    public VideoOutputUnavailableException()
        : this("The video output cannot be created.") { }

    /// <summary>Initializes a new instance of the <see cref="VideoOutputUnavailableException"/> class with a message.</summary>
    /// <param name="message">What happened, for a log.</param>
    public VideoOutputUnavailableException(string message)
        : base(message) { }

    /// <summary>Initializes a new instance of the <see cref="VideoOutputUnavailableException"/> class with a message and its cause.</summary>
    /// <param name="message">What happened, for a log.</param>
    /// <param name="innerException">The cause.</param>
    public VideoOutputUnavailableException(string message, Exception? innerException)
        : base(message, innerException) { }

    /// <summary>Initializes a new instance of the <see cref="VideoOutputUnavailableException"/> class with its reason.</summary>
    /// <param name="reason">What stands in the way.</param>
    /// <param name="message">What happened, for a log.</param>
    public VideoOutputUnavailableException(VideoOutputReason reason, string message)
        : base(message) => Reason = reason;

    /// <summary>Gets what stands in the way, for the application to put into words.</summary>
    public VideoOutputReason Reason { get; }
}
