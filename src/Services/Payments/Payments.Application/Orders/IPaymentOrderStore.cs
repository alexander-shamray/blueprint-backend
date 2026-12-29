using Payments.Domain.Intents;
using Payments.Domain.Orders;

namespace Payments.Application.Orders;

/// <summary>Payments' record of the order (§3.2), in raw statements on the unit of work's transaction.</summary>
/// <remarks>A port, not <c>IUnitOfWork.ExecuteRawAsync</c>, since <see cref="LockAsync"/> returns a row.</remarks>
public interface IPaymentOrderStore
{
    /// <param name="channel">The one the order asked for by name, configured or not; null where it named none.</param>
    Task RecordPlacedAsync(
        OrderId id,
        Guid customerId,
        decimal total,
        decimal authorisationAmount,
        string currency,
        DateTimeOffset placedAt,
        IReadOnlyList<Guid> erasedUnder,
        string? channel,
        CancellationToken ct);

    Task RecordCancelledAsync(OrderId id, DateTimeOffset cancelledAt, CancellationToken ct);

    /// <summary>Records the despatch, the first one's instant however often it is delivered (ADR-373).</summary>
    Task RecordDispatchedAsync(OrderId id, DateTimeOffset dispatchedAt, CancellationToken ct);

    /// <summary>Replaces the total with an amendment's, at its revision; the caller holds the lock (ADR-322).</summary>
    Task RecordAmendedAsync(OrderId id, int revision, decimal total, string currency, CancellationToken ct);

    /// <summary>Replaces both amounts with a later attempt's, and never an earlier one's; the caller holds the lock.
    /// </summary>
    Task RecordRepricedAsync(
        OrderId id,
        int attempt,
        decimal total,
        decimal authorisationAmount,
        string currency,
        CancellationToken ct);

    /// <summary>Records the highest attempt ended and its first instant; the caller holds the lock.</summary>
    Task RecordAttemptEndedAsync(OrderId id, int attempt, DateTimeOffset endedAt, CancellationToken ct);

    /// <summary>Records what a customer agreed to pay above what is held; the caller locks first (ADR-372).</summary>
    Task RecordSupplementAsync(PaymentIntentId payment, decimal amount, string currency, CancellationToken ct);

    /// <summary>Records the revision a supplement was applied at; the caller holds the lock (ADR-372).</summary>
    Task ApplySupplementAsync(PaymentIntentId payment, int revision, CancellationToken ct);

    /// <summary>Records that a supplement's proposal closed unapplied; the caller holds the lock (ADR-372).</summary>
    Task CloseSupplementAsync(PaymentIntentId payment, DateTimeOffset closedAt, CancellationToken ct);

    /// <summary>The order's record with its supplements, held to the commit; null before any event of it.</summary>
    Task<PaymentOrderRecord?> LockAsync(OrderId id, CancellationToken ct);

    /// <summary>
    /// Replaces the subject's payer id with the empty id on every record not placed under the request, and returns
    /// how many (ADR-092, ADR-141).
    /// </summary>
    Task<int> AnonymiseCustomerAsync(Guid subjectId, Guid requestId, CancellationToken ct);

    /// <summary>Replaces one record's payer id with the empty id while it is still the customer's (ADR-097).</summary>
    Task<int> AnonymiseOrderAsync(OrderId id, Guid customerId, CancellationToken ct);
}
