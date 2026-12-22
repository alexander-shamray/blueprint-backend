using System.Data;
using Common.Application;
using Common.Infrastructure.Switching;
using Common.Infrastructure.Tracing;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Persistence;

namespace Ordering.Infrastructure.Pricing;

/// <summary>The rows of <see cref="PricingReservation"/>, as placing an order writes them.</summary>
internal interface IReservationLedger
{
    /// <summary>Committed at once, before the service is asked.</summary>
    Task OpenAsync(OrderId order, CancellationToken ct);

    /// <summary>Written in the caller's transaction; false where the reservation was given back first.</summary>
    Task<bool> KeepAsync(OrderId order, CancellationToken ct);

    /// <summary>Changes nothing where an order kept the reservation, and throws nothing.</summary>
    Task GiveBackAsync(OrderId order);
}

/// <summary>Wakes <see cref="ReservationWorker"/> for a reservation given back, so that a customer who corrects an
/// order soon finds their own code free (ADR-352).</summary>
internal sealed class ReservationSignal : PassSignal;

internal sealed class ReservationLedger(
    IDbConnectionFactory connections,
    OrderingDbContext db,
    ReservationSignal wake,
    ILogger<ReservationLedger> log) : IReservationLedger
{
    /// <summary>How long a reservation stands with no order before it counts as abandoned, as when the host stopped
    /// between the two: the claim's lease, which is above a request's deadline (ADR-219).</summary>
    /// <remarks>No correctness rests on its length, since <see cref="KeepAsync"/> refuses a row given back.</remarks>
    internal static readonly TimeSpan AbandonedAfter = IdempotencyRetention.ClaimLease;

    private static readonly Action<ILogger, Guid, Exception?> NotGivenBack =
        LoggerMessage.Define<Guid>(
            LogLevel.Warning,
            new EventId(1, nameof(NotGivenBack)),
            "The pricing reservation for order {OrderId}, which was not placed, could not be given back; it is " +
            "released once it counts as abandoned.");

    // The trace is stamped here and at no later write: what confirms or cancels an order writes no row (ADR-352).
    private const string OpenSql =
        $"""
        INSERT INTO ordering.PricingReservations
            (OrderId, State, Attempts, NextAttemptAt, TraceParent, TraceState)
        VALUES (
            @OrderId,
            '{nameof(PricingReservationState.Asked)}',
            0,
            DATEADD(second, @AbandonedSeconds, SYSDATETIMEOFFSET()),
            @TraceParent,
            @TraceState);
        """;

    private const string GiveBackSql =
        $"""
        UPDATE ordering.PricingReservations
        SET
            State         = '{nameof(PricingReservationState.GivenBack)}',
            NextAttemptAt = SYSDATETIMEOFFSET()
        WHERE OrderId = @OrderId
            AND State = '{nameof(PricingReservationState.Asked)}';
        """;

    // One statement, so nothing gives the row back between its read and its move.
    private const string KeepSql =
        $$"""
        UPDATE ordering.PricingReservations
        SET
            State         = '{{nameof(PricingReservationState.Kept)}}',
            NextAttemptAt = SYSDATETIMEOFFSET()
        WHERE OrderId = {0}
            AND State = '{{nameof(PricingReservationState.Asked)}}';
        """;

    public async Task OpenAsync(OrderId order, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();
        StagedTrace placing = StagedTrace.Current;

        await connection.ExecuteAsync(
            new CommandDefinition(
                OpenSql,
                new
                {
                    OrderId = order.Value,
                    AbandonedSeconds = (int)AbandonedAfter.TotalSeconds,
                    TraceParent = placing.Parent,
                    TraceState = placing.State
                },
                cancellationToken: ct));
    }

    public async Task<bool> KeepAsync(OrderId order, CancellationToken ct)
    {
        // As in EfUnitOfWork.ExecuteRawAsync: with no transaction, the row would be kept with no order saved.
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "A reservation is kept only inside the unit of work's transaction (§6.3).");
        }

        return await db.Database.ExecuteSqlRawAsync(KeepSql, [order.Value], ct) == 1;
    }

    public async Task GiveBackAsync(OrderId order)
    {
        try
        {
            using IDbConnection connection = connections.Create();

            // No token, since a customer who went away is one reason to be here. Where a commit's answer was lost,
            // the row's lock makes this wait for what became of it.
            await connection.ExecuteAsync(GiveBackSql, new { OrderId = order.Value });
            wake.Raise();
        }
        catch (Exception e)
        {
            NotGivenBack(log, order.Value, e);
        }
    }
}
