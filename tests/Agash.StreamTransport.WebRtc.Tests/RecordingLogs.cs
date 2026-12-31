using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Agash.StreamTransport.WebRtc.Tests;

/// <summary>Keeps every message logged.</summary>
internal sealed class RecordingLogs : ILoggerFactory, ILogger
{
    private readonly ConcurrentQueue<string> _messages = new();

    public List<string> Messages => [.. _messages];

    public ILogger CreateLogger(string categoryName) => this;

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter
    ) => _messages.Enqueue(formatter(state, exception));

    public void AddProvider(ILoggerProvider provider) { }

    public void Dispose() { }
}
