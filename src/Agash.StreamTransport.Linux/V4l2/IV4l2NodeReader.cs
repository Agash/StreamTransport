namespace Agash.StreamTransport.Linux.V4l2;

/// <summary>Asks a video device node what it is.</summary>
internal interface IV4l2NodeReader
{
    /// <summary>Opens the node, asks it and closes it again.</summary>
    /// <param name="path">The node.</param>
    /// <returns>Its answer.</returns>
    V4l2Node Read(string path);
}
