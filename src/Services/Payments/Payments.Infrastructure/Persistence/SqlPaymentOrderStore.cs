using System.Data.Common;
using System.Text.Json;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Payments.Application.Orders;
using Payments.Domain.Intents;
using Payments.Domain.Orders;

namespace Payments.Infrastructure.Persistence;

internal sealed class SqlPaymentOrderStore(PaymentsDbContext db) : IPaymentOrderStore
{
    // HOLDLOCK: two first writes meet on the key-range lock, so the loser updates rather than failing its insert.
    // A placement is older than an amendment (ADR-322) and than a repricing, so what either wrote first stands.
    private const string PlacedSql =
        """
        UPDATE payments.PaymentOrders WITH (UPDLOCK, HOLDLOCK)
        SET CustomerId = @CustomerId,
            TotalAmount = CASE WHEN Revision IS NULL AND Attempt = 1 THEN @TotalAmount ELSE TotalAmount END,
            AuthorisationAmount = CASE WHEN Attempt = 1 THEN @AuthorisationAmount ELSE AuthorisationAmount END,
            Currency = @Currency, PlacedAt = @PlacedAt, Channel = @Channel,
            ErasedUnder = @ErasedUnder
        WHERE OrderId = @OrderId;

        IF @@ROWCOUNT = 0
            INSERT INTO payments.PaymentOrders
                (OrderId, CustomerId, TotalAmount, AuthorisationAmount, Currency, PlacedAt, Channel, ErasedUnder)
            VALUES
                (@OrderId, @CustomerId, @TotalAmount, @AuthorisationAmount, @Currency, @PlacedAt, @Channel,
                @ErasedUnder);
        """;

    // COALESCE keeps the first cancellation's instant, which a redelivery does not move.
    private const string CancelledSql =
        """
        UPDATE payments.PaymentOrders WITH (UPDLOCK, HOLDLOCK)
        SET CancelledAt = COALESCE(CancelledAt, @CancelledAt)
        WHERE OrderId = @OrderId;

        IF @@ROWCOUNT = 0
            INSERT INTO payments.PaymentOrders (OrderId, CancelledAt)
            VALUES (@OrderId, @CancelledAt);
        """;

    // COALESCE as CancelledSql has it. A despatch can be handled before the placement, which fills its own columns.
    private const string DispatchedSql =
        """
        UPDATE payments.PaymentOrders WITH (UPDLOCK, HOLDLOCK)
        SET DispatchedAt = COALESCE(DispatchedAt, @DispatchedAt)
        WHERE OrderId = @OrderId;

        IF @@ROWCOUNT = 0
            INSERT INTO payments.PaymentOrders (OrderId, DispatchedAt)
            VALUES (@OrderId, @DispatchedAt);
        """;

    // Unguarded: the caller read the revision under LockSql's lock and holds it to the commit (ADR-322). A row
    // older than the authorisation amount reads the total in its place, so the total it loses is kept there.
    private const string AmendedSql =
        """
        UPDATE payments.PaymentOrders WITH (UPDLOCK, HOLDLOCK)
        SET AuthorisationAmount = COALESCE(AuthorisationAmount, TotalAmount),
            TotalAmount = @TotalAmount, Currency = @Currency, Revision = @Revision
        WHERE OrderId = @OrderId;

        IF @@ROWCOUNT = 0
            INSERT INTO payments.PaymentOrders (OrderId, TotalAmount, Currency, Revision)
            VALUES (@OrderId, @TotalAmount, @Currency, @Revision);
        """;

    // Only a later attempt writes. An amendment is of a confirmed order, so its total is newer than any repricing.
    private const string RepricedSql =
        """
        UPDATE payments.PaymentOrders WITH (UPDLOCK, HOLDLOCK)
        SET TotalAmount = CASE WHEN Revision IS NULL THEN @TotalAmount ELSE TotalAmount END,
            AuthorisationAmount = @AuthorisationAmount, Currency = @Currency, Attempt = @Attempt
        WHERE OrderId = @OrderId
            AND Attempt < @Attempt;

        IF @@ROWCOUNT = 0 AND NOT EXISTS (SELECT 1 FROM payments.PaymentOrders WHERE OrderId = @OrderId)
            INSERT INTO payments.PaymentOrders (OrderId, TotalAmount, AuthorisationAmount, Currency, Attempt)
            VALUES (@OrderId, @TotalAmount, @AuthorisationAmount, @Currency, @Attempt);
        """;

    // The highest attempt ended stands, at its first instant. Each CASE reads the row as it was before the update.
    private const string AttemptEndedSql =
        """
        UPDATE payments.PaymentOrders WITH (UPDLOCK, HOLDLOCK)
        SET EndedAttempt = CASE WHEN EndedAttempt >= @Attempt THEN EndedAttempt ELSE @Attempt END,
            AttemptEndedAt = CASE WHEN EndedAttempt >= @Attempt THEN AttemptEndedAt ELSE @EndedAt END
        WHERE OrderId = @OrderId;

        IF @@ROWCOUNT = 0
            INSERT INTO payments.PaymentOrders (OrderId, EndedAttempt, AttemptEndedAt)
            VALUES (@OrderId, @Attempt, @EndedAt);
        """;

    // HOLDLOCK locks the key range when the row is absent, so a first insert waits behind this read.
    private const string LockSql =
        """
        SELECT OrderId, CustomerId, TotalAmount, AuthorisationAmount, Currency, PlacedAt, CancelledAt, Revision,
            DispatchedAt, Attempt, EndedAttempt, AttemptEndedAt, Channel
        FROM payments.PaymentOrders WITH (UPDLOCK, HOLDLOCK)
        WHERE OrderId = @OrderId;

        SELECT Sequence, Amount, Currency, ClosedAt, AppliedRevision
        FROM payments.PaymentSupplements
        WHERE OrderId = @OrderId
        ORDER BY Sequence;
        """;

    // Unguarded, as AmendedSql is: every writer of the row holds LockSql's lock on the order. What was agreed to is
    // written once, and a close that came first keeps its instant.
    private const string SupplementSql =
        """
        UPDATE payments.PaymentSupplements
        SET Amount = COALESCE(Amount, @Amount), Currency = COALESCE(Currency, @Currency)
        WHERE OrderId = @OrderId
            AND Sequence = @Sequence;

        IF @@ROWCOUNT = 0
            INSERT INTO payments.PaymentSupplements (OrderId, Sequence, Amount, Currency)
            VALUES (@OrderId, @Sequence, @Amount, @Currency);
        """;

    private const string ApplySupplementSql =
        """
        UPDATE payments.PaymentSupplements
        SET AppliedRevision = COALESCE(AppliedRevision, @Revision)
        WHERE OrderId = @OrderId
            AND Sequence = @Sequence;

        IF @@ROWCOUNT = 0
            INSERT INTO payments.PaymentSupplements (OrderId, Sequence, AppliedRevision)
            VALUES (@OrderId, @Sequence, @Revision);
        """;

    private const string CloseSupplementSql =
        """
        UPDATE payments.PaymentSupplements
        SET ClosedAt = COALESCE(ClosedAt, @ClosedAt)
        WHERE OrderId = @OrderId
            AND Sequence = @Sequence;

        IF @@ROWCOUNT = 0
            INSERT INTO payments.PaymentSupplements (OrderId, Sequence, ClosedAt)
            VALUES (@OrderId, @Sequence, @ClosedAt);
        """;

    // The rows before their entries in CustomerId's index, the order AnonymiseOrderSql takes the two in: the update
    // alone would hold an entry whose row that statement has, and each would wait on the other.
    private const string HoldRowsSql =
        """
        DECLARE @held int = (
            SELECT COUNT(*)
            FROM payments.PaymentOrders WITH (UPDLOCK, FORCESEEK (PK_PaymentOrders (OrderId)))
            WHERE OrderId IN (SELECT OrderId FROM payments.PaymentOrders WHERE CustomerId = @SubjectId));
        """;

    // The empty id names nobody and, unlike NULL, is not "the order has not arrived yet" (§3.2); the money stays.
    // HOLDLOCK takes a range lock even where the subject has no order, held to the commit that writes the audit row:
    // a placement meanwhile waits, and its erased check then sees that row. An order listing the request was placed
    // under it, so it keeps its payer (ADR-141). The list goes with the payer: it names the buyer to whoever can
    // join it to an open request (ADR-141).
    private const string AnonymiseSql =
        $"""
        {HoldRowsSql}

        UPDATE o
        SET CustomerId = '00000000-0000-0000-0000-000000000000', ErasedUnder = N'[]'
        FROM payments.PaymentOrders AS o WITH (UPDLOCK, HOLDLOCK, FORCESEEK)
        WHERE o.CustomerId = @SubjectId
            AND NOT EXISTS (SELECT 1 FROM OPENJSON(o.ErasedUnder) AS u WHERE u.value = @RequestId);
        """;

    private const string AnonymiseOrderSql =
        """
        UPDATE payments.PaymentOrders
        SET CustomerId = '00000000-0000-0000-0000-000000000000', ErasedUnder = N'[]'
        WHERE OrderId = @OrderId
            AND CustomerId = @CustomerId;
        """;

    private sealed record Row(
        Guid OrderId,
        Guid? CustomerId,
        decimal? TotalAmount,
        decimal? AuthorisationAmount,
        string? Currency,
        DateTimeOffset? PlacedAt,
        DateTimeOffset? CancelledAt,
        int? Revision,
        DateTimeOffset? DispatchedAt,
        int Attempt,
        int? EndedAttempt,
        DateTimeOffset? AttemptEndedAt,
        string? Channel);

    public async Task RecordPlacedAsync(
        OrderId id,
        Guid customerId,
        decimal total,
        decimal authorisationAmount,
        string currency,
        DateTimeOffset placedAt,
        IReadOnlyList<Guid> erasedUnder,
        string? channel,
        CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();

        await connection.ExecuteAsync(
            new CommandDefinition(
                PlacedSql,
                new
                {
                    OrderId = id.Value,
                    CustomerId = customerId,
                    TotalAmount = total,
                    AuthorisationAmount = authorisationAmount,
                    Currency = currency,
                    PlacedAt = placedAt,
                    Channel = channel,
                    ErasedUnder = JsonSerializer.Serialize(erasedUnder)
                },
                transaction,
                cancellationToken: ct));
    }

    public async Task RecordCancelledAsync(OrderId id, DateTimeOffset cancelledAt, CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();

        await connection.ExecuteAsync(
            new CommandDefinition(
                CancelledSql,
                new { OrderId = id.Value, CancelledAt = cancelledAt },
                transaction,
                cancellationToken: ct));
    }

    public async Task RecordDispatchedAsync(OrderId id, DateTimeOffset dispatchedAt, CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();

        await connection.ExecuteAsync(
            new CommandDefinition(
                DispatchedSql,
                new { OrderId = id.Value, DispatchedAt = dispatchedAt },
                transaction,
                cancellationToken: ct));
    }

    public async Task RecordAmendedAsync(
        OrderId id,
        int revision,
        decimal total,
        string currency,
        CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();

        await connection.ExecuteAsync(
            new CommandDefinition(
                AmendedSql,
                new { OrderId = id.Value, TotalAmount = total, Currency = currency, Revision = revision },
                transaction,
                cancellationToken: ct));
    }

    public async Task RecordRepricedAsync(
        OrderId id,
        int attempt,
        decimal total,
        decimal authorisationAmount,
        string currency,
        CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();

        await connection.ExecuteAsync(
            new CommandDefinition(
                RepricedSql,
                new
                {
                    OrderId = id.Value,
                    Attempt = attempt,
                    TotalAmount = total,
                    AuthorisationAmount = authorisationAmount,
                    Currency = currency
                },
                transaction,
                cancellationToken: ct));
    }

    public async Task RecordAttemptEndedAsync(OrderId id, int attempt, DateTimeOffset endedAt, CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();

        await connection.ExecuteAsync(
            new CommandDefinition(
                AttemptEndedSql,
                new { OrderId = id.Value, Attempt = attempt, EndedAt = endedAt },
                transaction,
                cancellationToken: ct));
    }

    public async Task RecordSupplementAsync(
        PaymentIntentId payment,
        decimal amount,
        string currency,
        CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();

        await connection.ExecuteAsync(
            new CommandDefinition(
                SupplementSql,
                new { OrderId = payment.Order.Value, payment.Sequence, Amount = amount, Currency = currency },
                transaction,
                cancellationToken: ct));
    }

    public async Task ApplySupplementAsync(PaymentIntentId payment, int revision, CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();

        await connection.ExecuteAsync(
            new CommandDefinition(
                ApplySupplementSql,
                new { OrderId = payment.Order.Value, payment.Sequence, Revision = revision },
                transaction,
                cancellationToken: ct));
    }

    public async Task CloseSupplementAsync(PaymentIntentId payment, DateTimeOffset closedAt, CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();

        await connection.ExecuteAsync(
            new CommandDefinition(
                CloseSupplementSql,
                new { OrderId = payment.Order.Value, payment.Sequence, ClosedAt = closedAt },
                transaction,
                cancellationToken: ct));
    }

    public async Task<PaymentOrderRecord?> LockAsync(OrderId id, CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();

        using SqlMapper.GridReader batch = await connection.QueryMultipleAsync(
            new CommandDefinition(LockSql, new { OrderId = id.Value }, transaction, cancellationToken: ct));

        Row? row = await batch.ReadSingleOrDefaultAsync<Row>();
        PaymentSupplement[] supplements =
        [
            .. (await batch.ReadAsync<PaymentSupplement>()).Select(s => s with { Currency = s.Currency?.Trim() })
        ];

        return row is null
            ? null
            : new PaymentOrderRecord(
                new OrderId(row.OrderId),
                row.CustomerId,
                row.TotalAmount,
                row.Currency?.Trim(),
                row.PlacedAt,
                row.CancelledAt,
                row.AuthorisationAmount,
                row.Revision,
                row.DispatchedAt)
            {
                Supplements = supplements,
                Attempt = row.Attempt,
                EndedAttempt = row.EndedAttempt,
                AttemptEndedAt = row.AttemptEndedAt,
                Channel = row.Channel
            };
    }

    public async Task<int> AnonymiseCustomerAsync(Guid subjectId, Guid requestId, CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();

        // As the column's JSON spells a Guid, which is what an order's list is matched against.
        return await connection.ExecuteAsync(
            new CommandDefinition(
                AnonymiseSql,
                new { SubjectId = subjectId, RequestId = requestId.ToString() },
                transaction,
                cancellationToken: ct));
    }

    public async Task<int> AnonymiseOrderAsync(OrderId id, Guid customerId, CancellationToken ct)
    {
        (DbConnection connection, DbTransaction transaction) = Current();

        return await connection.ExecuteAsync(
            new CommandDefinition(
                AnonymiseOrderSql,
                new { OrderId = id.Value, CustomerId = customerId },
                transaction,
                cancellationToken: ct));
    }

    private (DbConnection, DbTransaction) Current()
    {
        IDbContextTransaction? current = db.Database.CurrentTransaction;

        // As in EfUnitOfWork.ExecuteRawAsync: with no transaction, the statement would autocommit outside the unit.
        if (current is null)
        {
            throw new InvalidOperationException(
                "The order record is written only inside the unit of work's transaction (§6.3).");
        }

        return (db.Database.GetDbConnection(), current.GetDbTransaction());
    }
}
