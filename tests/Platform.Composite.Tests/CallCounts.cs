using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace Platform.Composite.Tests;

/// <summary>What one <see cref="InProcessGrpc"/> counted, by route and method, since this was made.</summary>
public sealed class CallCounts : IDisposable
{
    private readonly ConcurrentDictionary<(string Route, string Method), long> _counts = new();
    private readonly MeterListener _listener = new();

    public CallCounts(InProcessGrpc grpc)
    {
        ArgumentNullException.ThrowIfNull(grpc);

        // By reference, since a second composite host in the process publishes a meter of the same name.
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (ReferenceEquals(instrument.Meter, grpc.Meter) && instrument.Name == InProcessGrpc.CallsInstrument)
                listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<long>(Record);
        _listener.Start();
    }

    public long InProcess(string method) => _counts.GetValueOrDefault((InProcessGrpc.InProcessRoute, method));

    public long Wire(string method) => _counts.GetValueOrDefault((InProcessGrpc.WireRoute, method));

    /// <summary>Every count so far, for a later reading to be taken against.</summary>
    public IReadOnlyDictionary<(string Route, string Method), long> Snapshot() =>
        new Dictionary<(string Route, string Method), long>(_counts);

    public void Dispose() => _listener.Dispose();

    private void Record(
        Instrument instrument,
        long measurement,
        ReadOnlySpan<KeyValuePair<string, object?>> tags,
        object? state)
    {
        string route = "";
        string method = "";
        foreach (KeyValuePair<string, object?> tag in tags)
        {
            if (tag.Key == InProcessGrpc.RouteTag)
                route = (string)tag.Value!;
            else if (tag.Key == InProcessGrpc.MethodTag)
                method = (string)tag.Value!;
        }

        _counts.AddOrUpdate((route, method), measurement, (_, count) => count + measurement);
    }
}
