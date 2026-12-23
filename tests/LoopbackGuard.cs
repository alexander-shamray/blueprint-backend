using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using Xunit;

[assembly: AssemblyFixture(typeof(LoopbackGuard))]

/// <summary>Fails the run of a test process that listens beyond loopback, where Windows' firewall stops it to ask.
/// </summary>
internal sealed class LoopbackGuard : IAsyncDisposable
{
    private static readonly ConcurrentDictionary<string, byte> Beyond = new();
    private static AcceptListener? _listener;

    [ModuleInitializer]
    internal static void Watch() => _listener = new AcceptListener();

    public ValueTask DisposeAsync()
    {
        _listener?.Dispose();

        return Beyond.IsEmpty
            ? ValueTask.CompletedTask
            : throw new InvalidOperationException(
                $"A test in this process listened on {string.Join(" and ", Beyond.Keys.Order())}, which is not " +
                "loopback. Bind it to 127.0.0.1; a Kestrel:Endpoints entry in configuration outranks --urls and " +
                "UseUrls.");
    }

    /// <summary>The address in a socket address's own text, or null where only this machine reaches it.</summary>
    internal static string? AddressBeyondLoopback(string socketAddress)
    {
        string[] parts = socketAddress.Split(':', 3);

        // After the family's two bytes: the port and the address, with IPv6's flow label between them.
        Range? address = parts[0] switch
        {
            "InterNetwork" => 2..6,
            "InterNetworkV6" => 6..22,
            _ => null
        };

        if (address is null)
            return parts[0] == "Unix" ? null : socketAddress;

        byte[] bytes =
            [.. parts[2].Trim('{', '}').Split(',').Select(b => byte.Parse(b, CultureInfo.InvariantCulture))];
        IPAddress ip = new(bytes[address.Value]);

        return IPAddress.IsLoopback(ip) ? null : ip.ToString();
    }

    // The runtime reports an accept and no listen, so a listener that never accepts goes unseen, and the address
    // comes without its port.
    private sealed class AcceptListener : EventListener
    {
        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name == "System.Net.Sockets")
                EnableEvents(eventSource, EventLevel.Informational);
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            if (eventData is { EventName: "AcceptStart", Payload: [string socketAddress, ..] } &&
                AddressBeyondLoopback(socketAddress) is { } address)
            {
                Beyond.TryAdd(address, 0);
            }
        }
    }
}
