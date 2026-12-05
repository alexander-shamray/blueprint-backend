using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Platform.Composite.Tests;

/// <summary>What MassTransit logged through one host's own logger factory, kept with that host's name.</summary>
/// <remarks>The library reaches its logger through a context of its own and not through the container, so which
/// host's factory a line arrives at is the thing a test reads here (ADR-226).</remarks>
public sealed class BusLines(string host, ConcurrentQueue<(string Host, string Line)> lines) : ILoggerProvider
{
    /// <summary>The category every logger of the library's is under.</summary>
    public const string Library = "MassTransit";

    public ILogger CreateLogger(string categoryName) =>
        categoryName.StartsWith(Library, StringComparison.Ordinal) ? new Kept(host, lines) : Dropped.Instance;

    public void Dispose()
    {
    }

    private sealed class Kept(string host, ConcurrentQueue<(string Host, string Line)> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            lines.Enqueue((host, formatter(state, exception)));
    }

    private sealed class Dropped : ILogger
    {
        public static readonly Dropped Instance = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => false;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
        }
    }
}
