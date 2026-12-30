namespace Agash.StreamTransport.Media;

/// <summary>How the producer and consumer of a Direct3D 11 texture take turns with it.</summary>
public enum D3D11SyncKind
{
    /// <summary>None: the producer's work is finished when the frame is delivered.</summary>
    None,

    /// <summary>An IDXGIKeyedMutex: acquire with <see cref="D3D11Sync.Value"/> before reading.</summary>
    KeyedMutex,

    /// <summary>An ID3D11Fence: wait for <see cref="D3D11Sync.Value"/>.</summary>
    Fence,
}
