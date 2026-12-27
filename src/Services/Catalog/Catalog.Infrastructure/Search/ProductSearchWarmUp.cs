using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Catalog.Infrastructure.Search;

/// <summary>
/// Reads every product the search finds into ADR-306's index at start, under the host's token rather than a
/// request's, so once it has finished a search reads only a delta and a request's deadline never cuts a large
/// catalogue's read short.
/// </summary>
public sealed class ProductSearchWarmUp(SqlProductSearch search, ILogger<ProductSearchWarmUp> log) : BackgroundService
{
    /// <summary>How long a failed read waits before the next; a search meanwhile reads for itself.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(5);

    // Compiled once, for CA1848 (ADR-019).
    private static readonly Action<ILogger, Exception?> ReadFailed =
        LoggerMessage.Define(
            LogLevel.Warning,
            new EventId(1, nameof(ReadFailed)),
            "The product search index's first read failed; retrying.");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (true)
        {
            try
            {
                await search.RefreshAsync(stoppingToken);
                return;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                ReadFailed(log, ex);
                await Task.Delay(RetryAfter, stoppingToken);
            }
        }
    }
}
