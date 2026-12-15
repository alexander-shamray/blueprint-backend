using System.Data;
using Common.Application;
using Common.Infrastructure.Switching;
using Dapper;
using Microsoft.Extensions.DependencyInjection;

namespace Ordering.Infrastructure.Persistence;

/// <summary>Deletes the rows of a customer's own tables that are past their window, a batch at a time.</summary>
/// <remarks>Apart from <c>RetentionPurgeService</c>, whose windows are housekeeping and not a customer's data
/// (ADR-053).</remarks>
public abstract class ExpiredRowsService(IServiceScopeFactory scopes, OperatorSwitches? switches)
    : SwitchedPollingWorker(switches)
{
    /// <summary>Small, so a batch holds its locks briefly beside the customers changing other rows.</summary>
    public const int BatchSize = 500;

    private bool _filled;

    protected override TimeSpan PassInterval => TimeSpan.FromHours(1);

    // A pass at start, or a deployment restarting more often than that would never apply the window.
    protected override bool PassAtStart => true;

    protected override bool PassFilled => _filled;

    /// <summary>Each statement with its window: it deletes <c>@BatchSize</c> rows at most, older than
    /// <c>@Before</c>.</summary>
    protected abstract IReadOnlyList<(string Sql, TimeSpan Window)> Deletes { get; }

    protected abstract void OnDeleted(int rows);

    protected override async Task RunPassAsync(CancellationToken stoppingToken) =>
        OnDeleted(await DeleteAsync(stoppingToken));

    /// <summary>One batch of each kind, public so tests drive it rather than race a timer (§12.4).</summary>
    public async Task<int> DeleteAsync(CancellationToken ct)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();

        // False until a batch fills, so a fault waits for the tick.
        _filled = false;

        using IDbConnection connection = scope.ServiceProvider.GetRequiredService<IDbConnectionFactory>().Create();
        DateTimeOffset now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();

        int deleted = 0;
        bool filled = false;
        foreach ((string sql, TimeSpan window) in Deletes)
        {
            int rows = await connection.ExecuteAsync(
                new CommandDefinition(sql, new { BatchSize, Before = now - window }, cancellationToken: ct));
            deleted += rows;
            filled |= rows == BatchSize;
        }

        _filled = filled;

        return deleted;
    }
}
