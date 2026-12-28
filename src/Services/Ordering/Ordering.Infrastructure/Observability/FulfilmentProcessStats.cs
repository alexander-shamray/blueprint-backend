using System.Data;
using Common.Application;
using Common.Infrastructure.Processes;
using Dapper;
using Microsoft.Extensions.Options;
using Ordering.Application.Orders;
using Ordering.Application.Orders.GetSagaState;
using Ordering.Infrastructure.Messaging;
using Ordering.Infrastructure.Persistence;

namespace Ordering.Infrastructure.Observability;

/// <summary>§9.6's saga as a process <see cref="ProcessMetrics"/> watches, each state by its own timer.</summary>
/// <remarks>It throws, and <see cref="ProcessMetrics"/> contains that into an absent series (§13.6).</remarks>
internal sealed class FulfilmentProcessStats(
    IDbConnectionFactory connections,
    IOptions<OrderFulfilmentTimeouts> timeouts,
    IPriceHoldRules hold) : IProcessStats
{
    /// <summary>How long past the timer that should have ended a state an instance in it is stuck (ADR-277).</summary>
    /// <remarks>Longer than the waits before <c>Confirmed</c> add up to, which <see cref="OldestSql"/>'s second
    /// half can overstate an age by.</remarks>
    public static readonly TimeSpan Margin = TimeSpan.FromHours(1);

    /// <summary>Bounds the statement, because gauge callbacks run on the metric reader's own thread.</summary>
    private const int CommandTimeoutSeconds = 2;

    // The index is named for the reason OutboxStats names its own (ADR-195). An instance with no StateEnteredAt, one
    // an older release wrote, counts from its start: early by at most the waits before it, where skipping it would
    // leave a lost timer unseen.
    private const string OldestSql =
        $"""
        SELECT DATEDIFF_BIG(millisecond, MIN(e.EnteredAt), SYSDATETIMEOFFSET()) / 1000.0
        FROM (
            SELECT EnteredAt = MIN(StateEnteredAt)
            FROM ordering.OrderFulfilmentStates WITH (INDEX({OrderFulfilmentStateConfiguration.StateAgeIndex}))
            WHERE CurrentState = @State
                AND StateEnteredAt IS NOT NULL
            UNION ALL
            SELECT MIN(StartedAt)
            FROM ordering.OrderFulfilmentStates WITH (INDEX({OrderFulfilmentStateConfiguration.StateAgeIndex}))
            WHERE CurrentState = @State
                AND StateEnteredAt IS NULL
        ) e;
        """;

    public string Process => OrderFulfilmentProcess.Name;

    /// <summary>Read afresh each time, since an operator may move a hold's limit as the host runs.</summary>
    public IReadOnlyDictionary<string, TimeSpan> Limits => new Dictionary<string, TimeSpan>
    {
        [nameof(OrderFulfilmentSaga.AwaitingStock)] = timeouts.Value.StockTimeoutDelay + Margin,
        // An extension stays in the state, so the age counts a held price's whole wait; and whether prices are held
        // now says nothing of the orders already waiting.
        [nameof(OrderFulfilmentSaga.AwaitingPayment)] =
            Longer(timeouts.Value.PaymentTimeoutDelay, hold.Current.OverallLimit) + Margin,
        [nameof(OrderFulfilmentSaga.EndingPayment)] = timeouts.Value.PaymentEndTimeoutDelay + Margin,
        // The order's limit, then the wait for its own word on it.
        [nameof(OrderFulfilmentSaga.AwaitingPrice)] =
            hold.Current.OverallLimit + timeouts.Value.PaymentTimeoutDelay + Margin,
        [nameof(OrderFulfilmentSaga.AwaitingConfirmation)] = timeouts.Value.ConfirmationTimeoutDelay + Margin,
        [nameof(OrderFulfilmentSaga.Confirmed)] = timeouts.Value.DespatchTimeoutDelay + Margin,
        // Two timers may be armed here, and the instance rests until the later one (ADR-025).
        [nameof(OrderFulfilmentSaga.Compensating)] =
            Longer(timeouts.Value.ReleaseTimeoutDelay, timeouts.Value.PaymentTimeoutDelay) + Margin
    };

    public double OldestAgeSeconds(string state)
    {
        using IDbConnection connection = connections.Create();

        // Ansi, as the column is: an nvarchar parameter would convert the column and lose the seek.
        return connection.ExecuteScalar<double?>(
            OldestSql,
            new { State = new DbString { Value = state, IsAnsi = true, Length = 64 } },
            commandTimeout: CommandTimeoutSeconds) ?? 0;
    }

    private static TimeSpan Longer(TimeSpan one, TimeSpan other) => one > other ? one : other;
}
