using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace OmniEurope.Mail.Tests;

/// <summary>Keeps every log entry, formatted message and structured values, so a test can read what was written.</summary>
internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<CapturedLog> _entries = new();

    public IReadOnlyList<CapturedLog> Entries => [.. _entries];

    /// <summary>Every message and every structured value, one per line: what a log sink could store.</summary>
    public string AllText => string.Join(
        Environment.NewLine,
        _entries.SelectMany(entry => new[] { entry.Message }.Concat(entry.Values.Select(v => $"{v.Key}={v.Value}"))));

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, _entries);

    public void Dispose()
    {
        // Nothing to release: the entries stay readable after the provider is disposed.
    }

    private sealed class CapturingLogger(string category, ConcurrentQueue<CapturedLog> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state as IEnumerable<KeyValuePair<string, object?>> ?? [];
            entries.Enqueue(new CapturedLog(category, logLevel, eventId.Id, formatter(state, exception), [.. values], exception));
        }
    }
}

/// <summary>One captured log entry.</summary>
internal sealed record CapturedLog(string Category, LogLevel Level, int EventId, string Message, IReadOnlyList<KeyValuePair<string, object?>> Values, Exception? Exception);
