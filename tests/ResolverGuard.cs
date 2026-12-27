using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Net;
using System.Runtime.CompilerServices;
using Xunit;

[assembly: AssemblyFixture(typeof(ResolverGuard))]

/// <summary>Fails the run of a test process that asks the system's resolver for another machine by a bare name.
/// </summary>
internal sealed class ResolverGuard : IAsyncDisposable
{
    private static readonly ConcurrentDictionary<string, byte> Asked = new(StringComparer.OrdinalIgnoreCase);
    private static ResolutionListener? _listener;

    [ModuleInitializer]
    internal static void Watch() => _listener = new ResolutionListener();

    public ValueTask DisposeAsync()
    {
        _listener?.Dispose();
        string[] bare = [.. Asked.Keys.Where(NamesAnotherMachineBare).Order(StringComparer.Ordinal)];

        return bare is []
            ? ValueTask.CompletedTask
            : throw new InvalidOperationException(
                $"A test in this process asked the system's resolver for {string.Join(" and ", bare)}. Windows asks " +
                "the whole network for a name without a dot and holds threads of its DNS service while it waits. " +
                "Give the host a loopback address, or turn off what dials the name.");
    }

    /// <summary>Whether a name has no dot and is not this machine's own.</summary>
    // A name under .invalid passes: a resolver refuses it at once (RFC 6761), where a closed loopback port keeps a
    // Windows caller waiting.
    internal static bool NamesAnotherMachineBare(string name) =>
        name.Length > 0 &&
        name.IndexOfAny(['.', ':']) < 0 &&
        !name.Equals("localhost", StringComparison.OrdinalIgnoreCase) &&
        !name.Equals(Dns.GetHostName(), StringComparison.OrdinalIgnoreCase);

    // The runtime's own lookups only: a native client, as SqlClient's on Windows, resolves without an event.
    private sealed class ResolutionListener : EventListener
    {
        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name == "System.Net.NameResolution")
                EnableEvents(eventSource, EventLevel.Informational);
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            if (eventData is { EventName: "ResolutionStart", Payload: [string name, ..] })
                Asked.TryAdd(name, 0);
        }
    }
}
