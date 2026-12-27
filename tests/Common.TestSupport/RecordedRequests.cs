using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;

namespace Common.TestSupport;

/// <summary>The tags one host's <c>http.server.request.duration</c> was recorded with, a request at a time.</summary>
public sealed class RecordedRequests : IDisposable
{
    private readonly ConcurrentQueue<Dictionary<string, object?>> _requests = new();
    private readonly SemaphoreSlim _recorded = new(0);
    private readonly MeterListener _listener = new();

    // Before the request it is to see: ASP.NET Core decides at a request's start who listens.
    public RecordedRequests(IServiceProvider host)
    {
        ArgumentNullException.ThrowIfNull(host);

        // A host's meters are scoped to its own factory, so another host in the process is not heard.
        IMeterFactory own = host.GetRequiredService<IMeterFactory>();
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Name == "http.server.request.duration" && ReferenceEquals(instrument.Meter.Scope, own))
                listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<double>((_, _, tags, _) =>
        {
            Dictionary<string, object?> request = [];
            foreach (KeyValuePair<string, object?> tag in tags)
                request[tag.Key] = tag.Value;

            _requests.Enqueue(request);
            _recorded.Release();
        });
        _listener.Start();
    }

    /// <summary>The next request's tags, waited for because they can be recorded after the response is read.</summary>
    public async Task<IReadOnlyDictionary<string, object?>> NextAsync(CancellationToken ct)
    {
        if (!await _recorded.WaitAsync(TimeSpan.FromSeconds(30), ct))
            throw new TimeoutException("No request was recorded.");

        return _requests.TryDequeue(out Dictionary<string, object?>? request)
            ? request
            : throw new InvalidOperationException("A request was counted and not kept.");
    }

    public void Dispose()
    {
        _listener.Dispose();
        _recorded.Dispose();
    }
}
