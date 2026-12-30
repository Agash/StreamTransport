using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Globalization;

namespace StreamTransport.Cli;

/// <summary>Adds up the library's metrics while a command runs, and prints them when it ends.</summary>
internal sealed class Counters : IDisposable
{
    private readonly ConcurrentDictionary<string, Series> _series = new(StringComparer.Ordinal);
    private readonly MeterListener _listener = new();

    public Counters()
    {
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
        _listener.Dispose();
        foreach (
            (string name, Series series) in _series.OrderBy(s => s.Key, StringComparer.Ordinal)
        )
        {
            Console.WriteLine($"counter {name} {series}");
        }
    }

    private void Add(
        Instrument instrument,
        double value,
        ReadOnlySpan<KeyValuePair<string, object?>> tags
    )
    {
        List<string> labels = [];
        foreach ((string key, object? tag) in tags)
        {
            labels.Add($"{key}={tag}");
        }

        _series
            .GetOrAdd(
                $"{instrument.Name}{{{string.Join(',', labels)}}}",
                static (_, distribution) => new Series(distribution),
                instrument is Histogram<double> or Histogram<long> or Histogram<int>
            )
            .Add(value);
    }

    private sealed class Series(bool distribution)
    {
        private readonly Lock _gate = new();
        private long _count;
        private double _sum;
        private double _least = double.MaxValue;
        private double _most = double.MinValue;

        public void Add(double value)
        {
            lock (_gate)
            {
                _count++;
                _sum += value;
                _least = Math.Min(_least, value);
                _most = Math.Max(_most, value);
            }
        }

        public override string ToString()
        {
            lock (_gate)
            {
                return distribution
                    ? string.Create(
                        CultureInfo.InvariantCulture,
                        $"mean {_sum / _count:0.#####} least {_least:0.#####} most {_most:0.#####} of {_count}"
                    )
                    : _sum.ToString(CultureInfo.InvariantCulture);
            }
        }
    }
}
