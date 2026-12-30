using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Globalization;

namespace StreamTransport.Cli;

/// <summary>
/// Adds up the library's metrics while a command runs, and prints them when it ends with what the process cost.
/// Every extreme carries when it happened, and what came after the start is also given by itself, so a slow frame in
/// the middle of a stream is not taken for one of the first.
/// </summary>
internal sealed class Counters : IDisposable
{
    // Opening devices, probing codecs and connecting are over by then.
    private static readonly TimeSpan _starting = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<Instrument, Labelled> _instruments = new();
    private readonly MeterListener _listener = new();
    private readonly TimeProvider _time = TimeProvider.System;
    private readonly long _started;
    private readonly DateTimeOffset _startedAt;
    private readonly ITimer _settling;
    private ProcessCost? _settled;

    public Counters()
    {
        _started = _time.GetTimestamp();
        _startedAt = _time.GetLocalNow();
        // ! The state is the object the callback was registered with.
        _settling = _time.CreateTimer(
            static state => ((Counters)state!).Settle(),
            this,
            _starting,
            Timeout.InfiniteTimeSpan
        );
        _listener.InstrumentPublished = static (instrument, listener) =>
        {
            if (instrument.Meter.Name.Contains("StreamTransport", StringComparison.Ordinal))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>(
            (instrument, value, tags, _) => Add(instrument, value, tags)
        );
        _listener.SetMeasurementEventCallback<int>(
            (instrument, value, tags, _) => Add(instrument, value, tags)
        );
        _listener.SetMeasurementEventCallback<double>(
            (instrument, value, tags, _) => Add(instrument, value, tags)
        );
        _listener.Start();
    }

    public void Dispose()
    {
        _settling.Dispose();
        var ended = ProcessCost.Now(_time);
        _listener.Dispose();
        foreach (
            string line in _instruments
                .SelectMany(static i => i.Value.Lines(i.Key.Name))
                .Order(StringComparer.Ordinal)
        )
        {
            Console.WriteLine($"counter {line}");
        }

        if (Volatile.Read(ref _settled) is { } settled)
        {
            Console.WriteLine(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"process after {_starting.TotalSeconds:0} s: {ended.Since(settled)}"
                )
            );
        }
    }

    private void Settle() => Volatile.Write(ref _settled, ProcessCost.Now(_time));

    private void Add(
        Instrument instrument,
        double value,
        ReadOnlySpan<KeyValuePair<string, object?>> tags
    ) =>
        _instruments
            .GetOrAdd(
                instrument,
                static (made, startedAt) =>
                    new Labelled(
                        made is Histogram<double> or Histogram<long> or Histogram<int>,
                        startedAt
                    ),
                _startedAt
            )
            .Add(value, tags, _time.GetElapsedTime(_started));

    // An instrument's series, one per set of labels. They are found by comparing the labels, so that counting
    // allocates nothing once each has been seen and the process's own cost can be read beside it.
    private sealed class Labelled(bool distribution, DateTimeOffset startedAt)
    {
        private readonly Lock _gate = new();
        private readonly List<(KeyValuePair<string, object?>[] Tags, Series Series)> _series = [];

        public void Add(double value, ReadOnlySpan<KeyValuePair<string, object?>> tags, TimeSpan at)
        {
            lock (_gate)
            {
                Find(tags).Add(value, at);
            }
        }

        public List<string> Lines(string name)
        {
            lock (_gate)
            {
                return
                [
                    .. _series.Select(s =>
                        $"{name}{{{string.Join(',', s.Tags.Select(static t => $"{t.Key}={t.Value}"))}}} {(distribution ? s.Series.Distribution(startedAt) : s.Series.Total)}"
                    ),
                ];
            }
        }

        private Series Find(ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            foreach ((KeyValuePair<string, object?>[] known, Series series) in _series)
            {
                if (tags.SequenceEqual(known))
                {
                    return series;
                }
            }

            Series added = new();
            _series.Add((tags.ToArray(), added));
            return added;
        }
    }

    private sealed class Series
    {
        private readonly Part _whole = new();
        private readonly Part _settled = new();

        public string Total => _whole.Sum.ToString(CultureInfo.InvariantCulture);

        public void Add(double value, TimeSpan at)
        {
            _whole.Add(value, at);
            if (at >= _starting)
            {
                _settled.Add(value, at);
            }
        }

        public string Distribution(DateTimeOffset startedAt) =>
            _settled.Count == 0
                ? _whole.Describe(startedAt)
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $"{_whole.Describe(startedAt)}; after {_starting.TotalSeconds:0} s {_settled.Describe(startedAt)}"
                );
    }

    private sealed class Part
    {
        private double _least = double.MaxValue;
        private double _most = double.MinValue;
        private TimeSpan _mostAt;

        public long Count { get; private set; }

        public double Sum { get; private set; }

        public void Add(double value, TimeSpan at)
        {
            Count++;
            Sum += value;
            _least = Math.Min(_least, value);
            if (value > _most)
            {
                _most = value;
                _mostAt = at;
            }
        }

        // The clock time is the one the log lines carry.
        public string Describe(DateTimeOffset startedAt) =>
            string.Create(
                CultureInfo.InvariantCulture,
                $"mean {Sum / Count:0.#####} least {_least:0.#####} most {_most:0.#####} at {startedAt + _mostAt:HH:mm:ss.fff} ({_mostAt.TotalSeconds:0.00} s in) of {Count}"
            );
    }
}
