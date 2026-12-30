using System.Buffers;
using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.WebRtc.Rtp.PayloadFormats;

/// <summary>
/// Builds an Annex-B access unit from NAL units that arrive whole or in fragments, into a buffer rented
/// from <see cref="ArrayPool{T}.Shared"/> that passes to the caller on completion.
/// </summary>
internal sealed class AnnexBAssembler : IDisposable
{
    private const int InitialSize = 64 * 1024;

    private byte[] _accessUnit = ArrayPool<byte>.Shared.Rent(InitialSize);
    private int _length;
    private int _fragmentStart = -1;

    private static ReadOnlySpan<byte> StartCode => [0, 0, 0, 1];

    /// <summary>Appends a whole NAL unit.</summary>
    public void AppendNal(ReadOnlySpan<byte> nal)
    {
        AbandonFragment();
        Append(StartCode);
        Append(nal);
    }

    /// <summary>Starts a fragmented NAL unit with its rebuilt header, dropping an unfinished one.</summary>
    public void StartFragment(ReadOnlySpan<byte> header)
    {
        AbandonFragment();
        _fragmentStart = _length;
        Append(StartCode);
        Append(header);
    }

    /// <summary>Appends a fragment's data; ignored when no fragmented NAL unit was started.</summary>
    public void AppendFragment(ReadOnlySpan<byte> data)
    {
        if (_fragmentStart >= 0)
        {
            Append(data);
        }
    }

    /// <summary>Ends the fragmented NAL unit, keeping it in the access unit.</summary>
    public void EndFragment() => _fragmentStart = -1;

    /// <summary>
    /// When <paramref name="marker"/> is set, hands over the access unit and starts the next; a fragmented
    /// NAL unit left unfinished is dropped from it.
    /// </summary>
    public bool TryComplete(bool marker, out EncodedFrameBuffer frame)
    {
        if (!marker)
        {
            frame = default;
            return false;
        }

        AbandonFragment();
        frame = new EncodedFrameBuffer(_accessUnit, _length);
        _accessUnit = ArrayPool<byte>.Shared.Rent(Math.Max(InitialSize, _length));
        _length = 0;
        return true;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_accessUnit.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(_accessUnit);
            _accessUnit = [];
        }
    }

    // A fragmented NAL unit that another unit or the end of the access unit interrupts lost its end.
    private void AbandonFragment()
    {
        if (_fragmentStart >= 0)
        {
            _length = _fragmentStart;
            _fragmentStart = -1;
        }
    }

    private void Append(ReadOnlySpan<byte> data)
    {
        if (_length + data.Length > _accessUnit.Length)
        {
            byte[] grown = ArrayPool<byte>.Shared.Rent(
                Math.Max(_accessUnit.Length * 2, _length + data.Length)
            );
            _accessUnit.AsSpan(0, _length).CopyTo(grown);
            ArrayPool<byte>.Shared.Return(_accessUnit);
            _accessUnit = grown;
        }

        data.CopyTo(_accessUnit.AsSpan(_length));
        _length += data.Length;
    }
}
