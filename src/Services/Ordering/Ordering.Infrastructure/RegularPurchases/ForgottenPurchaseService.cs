using System.Data;
using Common.Application;
using Common.Infrastructure.Switching;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ordering.Application.RegularPurchases;

namespace Ordering.Infrastructure.RegularPurchases;

/// <summary>Deletes each product of a profile not bought for <see cref="RegularPurchaseOptions.Window"/>, which
/// nothing else does for a customer who does no more here (ADR-353).</summary>
/// <remarks>Apart from <c>RetentionPurgeService</c> for <c>AbandonedCartService</c>'s reason (ADR-053).</remarks>
public sealed class ForgottenPurchaseService(
    IServiceScopeFactory scopes,
    RegularPurchaseOptions options,
    ILogger<ForgottenPurchaseService> log,
    OperatorSwitches? switches = null)
    : SwitchedPollingWorker(switches)
{
    /// <summary>The name ADR-113's switches would read; ADR-104 gives Ordering none, so here nothing does.</summary>
    public const string Name = "forgotten-purchases";

    /// <summary>Small, so a batch holds its locks briefly beside the profiles being derived.</summary>
    public const int BatchSize = 500;

    private static readonly Action<ILogger, int, Exception?> Deleted =
        LoggerMessage.Define<int>(
            LogLevel.Information,
            new EventId(1, nameof(Deleted)),
            "Deleted {Rows} regular purchase(s) past their window.");

    private static readonly Action<ILogger, Exception?> PassFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(2, nameof(PassFailed)),
            "Deleting regular purchases past their window failed; retrying next pass.");

    private const string Sql =
        """
        DELETE TOP (@BatchSize) FROM ordering.RegularPurchases
        WHERE LastBoughtAt < @Before;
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

    /// <summary>One batch, public so tests drive it rather than race a timer (§12.4).</summary>
    public async Task<int> DeleteAsync(CancellationToken ct)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();

        // False until a batch fills, so a fault waits for the tick.
        _filled = false;

        using IDbConnection connection = scope.ServiceProvider.GetRequiredService<IDbConnectionFactory>().Create();
        DateTimeOffset now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();

        int deleted = await connection.ExecuteAsync(
            new CommandDefinition(Sql, new { BatchSize, Before = now - options.Window }, cancellationToken: ct));
        _filled = deleted == BatchSize;

        return deleted;
    }
}
