using System.Data;
using Common.Application;
using Dapper;

namespace Payments.Application.Intents.GetPaymentAction;

/// <summary>§6.5's read of one pending payment's action, for the customer the order's record names (ADR-235).</summary>
/// <remarks>
/// Ownership is the statement's, so another customer's order and one that does not exist are one answer (§11.4).
/// The statement reads the status and the expiry itself rather than trusting the columns to have been cleared.
/// </remarks>
public sealed class GetPaymentActionHandler(IDbConnectionFactory connections, ICurrentUser user, TimeProvider clock)
    : IQueryHandler<GetPaymentActionQuery, PaymentActionView?>
{
    // The empty id is what §16.3's erasure leaves, and it is nobody's subject. The first payment's row is its live
    // attempt's, numbered as PaymentIntentId.First numbers it.
    private const string Sql =
        """
        SELECT
            Kind      = i.ActionKind,
            Value     = i.ActionValue,
            ExpiresAt = i.ActionExpiresAt
        FROM payments.PaymentOrders o
        INNER JOIN payments.PaymentIntents i
            ON i.OrderId = o.OrderId
            AND i.Sequence = CASE WHEN @Sequence = 0 THEN 1 - o.Attempt ELSE @Sequence END
        WHERE o.OrderId = @OrderId
            AND o.CustomerId = @Subject
            AND o.CustomerId <> '00000000-0000-0000-0000-000000000000'
            AND i.Status = 'Pending'
            AND i.ActionValue IS NOT NULL
            AND i.ActionExpiresAt > @Now;
        """;

    public async Task<PaymentActionView?> HandleAsync(GetPaymentActionQuery query, CancellationToken ct)
    {
        // A subject that is not a GUID owns no order, so it is the 404 every other case is, not a 500.
        if (!user.IsAuthenticated || !user.TryGetId(out Guid subject))
            return null;

        using IDbConnection connection = connections.Create();

        return await connection.QuerySingleOrDefaultAsync<PaymentActionView>(
            new CommandDefinition(
                Sql,
                new { query.OrderId, query.Sequence, Subject = subject, Now = clock.GetUtcNow() },
                cancellationToken: ct));
    }
}
