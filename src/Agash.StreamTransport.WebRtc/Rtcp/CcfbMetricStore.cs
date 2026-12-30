using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.WebRtc.Rtcp;

/// <summary>
/// The metrics of the report blocks being built or parsed, kept from one report to the next so that
/// reporting, once warm, allocates nothing. A block's metrics stay where they are until
/// <see cref="Clear"/>.
/// </summary>
public sealed class CcfbMetricStore
{
    private const int ChunkSize = 1024;

    private readonly List<CcfbMetric[]> _chunks = [];
    private int _chunk;
    private int _used;

    /// <summary>Room for a block's metrics, after those already handed out.</summary>
    /// <param name="count">How many.</param>
    /// <returns>The room.</returns>
    public Memory<CcfbMetric> Rent(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        while (_chunk < _chunks.Count && _chunks[_chunk].Length - _used < count)
        {
            _chunk++;
            _used = 0;
        }

        if (_chunk == _chunks.Count)
        {
            _chunks.Add(new CcfbMetric[Math.Max(ChunkSize, count)]);
            _used = 0;
        }

        Memory<CcfbMetric> room = _chunks[_chunk].AsMemory(_used, count);
        _used += count;
        return room;
    }

    /// <summary>Takes back every block's metrics, for the next report.</summary>
    public void Clear()
    {
        _chunk = 0;
        _used = 0;
    }
}
