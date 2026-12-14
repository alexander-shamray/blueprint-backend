using Testcontainers.MsSql;

namespace Common.TestSupport;

/// <summary>§14.1's SQL Server for a fixture, on a new container when the engine dies at start-up.</summary>
/// <remarks>§12.4 says why, and until which image.</remarks>
public sealed class SqlServerContainer : IAsyncDisposable
{
    private readonly CrashReplacement<MsSqlContainer> _sql = new(
        () => TestcontainersWarmUp.Build(() => new MsSqlBuilder(ComposeImage.Of("sql")).Build()),
        (container, ct) => container.StartAsync(ct),
        DaemonRetry.Backoff);

    public Task StartAsync(CancellationToken ct) => _sql.StartAsync(ct);

    /// <summary>Read after <see cref="StartAsync"/>, since a replacement publishes another port.</summary>
    public string GetConnectionString() => _sql.Current.GetConnectionString();

    public ValueTask DisposeAsync() => _sql.DisposeAsync();
}
