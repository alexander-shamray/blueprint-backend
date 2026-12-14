using Common.Application;

namespace Common.TestSupport;

/// <summary>No key has ever committed, for a test that places its orders outside the pipeline (§8.5).</summary>
public sealed class NoMarkers : IIdempotencyMarkerStore
{
    public Task<bool> ExistsAsync(string key, CancellationToken ct) => Task.FromResult(false);

    public Task MarkAsync(string key, CancellationToken ct) => Task.CompletedTask;
}
