using System.Data;
using Common.Application;
using Common.Infrastructure.Switching;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ordering.Application.RegularPurchases.RemindOfRunningOut;

namespace Ordering.Infrastructure.RegularPurchases;

/// <summary>Finds the customers with something newly running out and has each reminded, in a unit of its own
/// (ADR-364).</summary>
public sealed class RunningOutReminderService(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<RunningOutReminderService> log,
    OperatorSwitches? switches = null)
    : SwitchedPollingWorker(switches)
{
    /// <summary>The name ADR-113's switches would read; ADR-104 gives Ordering none, so here nothing does.</summary>
    public const string Name = "running-out-reminders";

    /// <summary>Customers a pass, so a backlog drains over several and each ends.</summary>
    public const int BatchSize = 100;

    // The row is the customer's own, so it is named by nothing (§13.4).
    private static readonly Action<ILogger, string, Exception?> Refused =
        LoggerMessage.Define<string>(
            LogLevel.Error,
            new EventId(1, nameof(Refused)),
            "A running-out reminder was not raised: {Cause}; a later pass tries it again.");

    private static readonly Action<ILogger, Exception?> PassFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(2, nameof(PassFailed)),
            "The running-out reminder pass failed; retrying next pass.");

    private const string DueSql =
        """
        SELECT TOP (@BatchSize) CustomerId
        FROM ordering.RunningOutReminders
        WHERE DueAt <= @Now
        ORDER BY DueAt;
        """;

    private bool _filled;

    public override string SwitchName => Name;

    // An estimate is a matter of days, so a quarter of an hour is prompt.
    protected override TimeSpan PassInterval => TimeSpan.FromMinutes(15);

    protected override bool PassAtStart => true;

    protected override bool PassFilled => _filled;

    protected override Task RunPassAsync(CancellationToken stoppingToken) => RunOnceAsync(stoppingToken);

    protected override void OnPassFailed(Exception exception) => PassFailed(log, exception);

    /// <summary>One batch, public so tests drive it rather than race a timer (§12.4); how many it dealt with.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        // False until a batch fills, so a fault waits for the tick.
        _filled = false;

        Guid[] due = await DueAsync(ct);
        int done = 0;

        foreach (Guid customer in due)
        {
            // One customer's fault stops no other's, since the longest due is first in every batch.
            try
            {
                await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                Result reminded = await scope.ServiceProvider
                    .GetRequiredService<IDispatcher>()
                    .SendAsync(new RemindOfRunningOutCommand(customer), ct);

                if (reminded.IsFailure)
                    Refused(log, reminded.Error.Code, null);
                else
                    done++;
            }
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                Refused(log, exception.GetType().Name, exception);
            }
        }

        // Only where every one was dealt with, or a batch that always failed would be asked for without a pause.
        _filled = done == BatchSize;

        return done;
    }

    private async Task<Guid[]> DueAsync(CancellationToken ct)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        using IDbConnection connection = scope.ServiceProvider.GetRequiredService<IDbConnectionFactory>().Create();

        return
        [
            .. await connection.QueryAsync<Guid>(
                new CommandDefinition(DueSql, new { BatchSize, Now = clock.GetUtcNow() }, cancellationToken: ct))
        ];
    }
}
