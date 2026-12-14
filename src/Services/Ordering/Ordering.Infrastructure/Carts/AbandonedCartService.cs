using System.Data;
using Common.Application;
using Common.Infrastructure.Switching;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ordering.Infrastructure.Carts;

/// <summary>Deletes each cart nobody has changed for its window in <see cref="CartOptions"/> (ADR-349, ADR-350).
/// </summary>
/// <remarks>Apart from <c>RetentionPurgeService</c>, whose windows are housekeeping and not a customer's data
/// (ADR-053).</remarks>
public sealed class AbandonedCartService(
    IServiceScopeFactory scopes,
    IOptions<CartOptions> options,
    ILogger<AbandonedCartService> log,
    OperatorSwitches? switches = null)
    : SwitchedPollingWorker(switches)
{
    /// <summary>The name ADR-113's switches would read; ADR-104 gives Ordering none, so here nothing does.</summary>
    public const string Name = "abandoned-carts";

    /// <summary>Small, so a batch holds its locks briefly beside the customers changing other carts.</summary>
    public const int BatchSize = 500;

    private static readonly Action<ILogger, int, Exception?> Deleted =
        LoggerMessage.Define<int>(
            LogLevel.Information,
            new EventId(1, nameof(Deleted)),
            "Deleted {Rows} abandoned cart(s).");

    private static readonly Action<ILogger, Exception?> PassFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(2, nameof(PassFailed)),
            "Deleting abandoned carts failed; retrying next pass.");

    private const string CustomersSql =
        """
        DELETE TOP (@BatchSize) FROM ordering.Carts
        WHERE ChangedAt < @Before;
        """;

    private const string VisitorsSql =
        """
        DELETE TOP (@BatchSize) FROM ordering.VisitorCarts
        WHERE ChangedAt < @Before;
        """;

    private bool _filled;

    public override string SwitchName => Name;

    protected override TimeSpan PassInterval => TimeSpan.FromHours(1);

    // A pass at start, or a deployment restarting more often than that would never apply the window.
    protected override bool PassAtStart => true;

    protected override bool PassFilled => _filled;

    protected override async Task RunPassAsync(CancellationToken stoppingToken) =>
        Deleted(log, await DeleteAsync(stoppingToken), null);

    protected override void OnPassFailed(Exception exception) => PassFailed(log, exception);

    /// <summary>One batch of each kind, public so tests drive it rather than race a timer (§12.4).</summary>
    public async Task<int> DeleteAsync(CancellationToken ct)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();

        // False until a batch fills, so a fault waits for the tick.
        _filled = false;

        using IDbConnection connection = scope.ServiceProvider.GetRequiredService<IDbConnectionFactory>().Create();
        DateTimeOffset now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();

        int customers = await DeleteAsync(CustomersSql, options.Value.AbandonedAfter);
        int visitors = await DeleteAsync(VisitorsSql, options.Value.VisitorAbandonedAfter);

        _filled = customers == BatchSize || visitors == BatchSize;

        return customers + visitors;

        Task<int> DeleteAsync(string sql, TimeSpan window) =>
            connection.ExecuteAsync(
                new CommandDefinition(sql, new { BatchSize, Before = now - window }, cancellationToken: ct));
    }
}
