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

    /// <summary>Where Receipts, on Wolverine as a trial, says its bus started.</summary>
    private const string Starter = "Receipts.Infrastructure.Messaging.BusStarter";

    /// <summary>A bus's line that it started.</summary>
    public const string Started = "Bus started";

    /// <summary>A consumer's line for a message it has finished.</summary>
    public const string Consumed = "RECEIVE";

    private static readonly string[] Read = [Started, Consumed];

    public ILogger CreateLogger(string categoryName) =>
        categoryName.StartsWith(Library, StringComparison.Ordinal) || categoryName == Starter
            ? new Kept(host, lines)
            : Dropped.Instance;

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
            Func<TState, Exception?, string> formatter)
        {
            string line = formatter(state, exception);

            // Only what a test reads: the queue is the world's, and every delivery of every suite logs here.
            if (Read.Any(start => line.StartsWith(start, StringComparison.Ordinal)))
                lines.Enqueue((host, line));
        }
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
