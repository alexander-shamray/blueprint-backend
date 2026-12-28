using Common.Application;
using Common.Contracts.Payments.V1;
using Common.Domain;
using Payments.Domain.Intents;
using Payments.Domain.Intents.Events;
using Payments.Domain.Refunds.Events;

namespace Payments.Application.Integration;

/// <summary>§9.3's allow-list: a domain event not in <see cref="Registry"/> never reaches the bus (§5.5).</summary>
internal sealed class PaymentsIntegrationEventMapper : IIntegrationEventMapper
{
    // §3.2's Publishes column; each contract takes its MessageId and CorrelationId from here, not Stage (§9.1).
    private static readonly Dictionary<Type, Func<IDomainEvent, object>> Registry = new()
    {
        // A supplement's verdict has a contract of its own: the saga, Notifications and the BFF read the first
        // payment's as facts about the order (ADR-372).
        [typeof(PaymentAuthorisedDomainEvent)] = e =>
            (PaymentAuthorisedDomainEvent)e is { Sequence: > 0 } supplement
                ? ToContract(supplement, supplement.Sequence)
                : ToContract((PaymentAuthorisedDomainEvent)e),
        [typeof(PaymentDeclinedDomainEvent)] = e =>
            (PaymentDeclinedDomainEvent)e is { Sequence: > 0 } supplement
                ? ToContract(supplement, supplement.Sequence)
                : ToContract((PaymentDeclinedDomainEvent)e),
        [typeof(PaymentActionRequiredDomainEvent)] = e => ToContract((PaymentActionRequiredDomainEvent)e),
        [typeof(PaymentCapturedDomainEvent)] = e => ToContract((PaymentCapturedDomainEvent)e),
        [typeof(PaymentCaptureFailedDomainEvent)] = e => ToContract((PaymentCaptureFailedDomainEvent)e),
        [typeof(PaymentRefundedDomainEvent)] = e => ToContract((PaymentRefundedDomainEvent)e),
        [typeof(PaymentRefundFailedDomainEvent)] = e => ToContract((PaymentRefundFailedDomainEvent)e),
        [typeof(PaymentReportedAfterCancellationDomainEvent)] =
            e => ToContract((PaymentReportedAfterCancellationDomainEvent)e),
        [typeof(PaymentAttemptEndedDomainEvent)] = e => ToContract((PaymentAttemptEndedDomainEvent)e)
    };

    public IReadOnlyList<object> Map(IReadOnlyList<IDomainEvent> domainEvents)
    {
        List<object> mapped = [];

        foreach (IDomainEvent domainEvent in domainEvents)
        {
            if (!Registry.TryGetValue(domainEvent.GetType(), out Func<IDomainEvent, object>? map))
                continue;                       // Unregistered → local-only. Not an error.

            mapped.Add(map(domainEvent));       // Registered and throwing → fails the command.
        }

        return mapped;
    }

    // The correlation is the order, on which §9.6's saga correlates every payment event.
    private static SupplementaryPaymentAuthorised ToContract(PaymentAuthorisedDomainEvent e, int sequence) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        Sequence = sequence,
        Reference = e.Reference,
        Amount = PaymentAmounts.AtExponent(e.Amount, e.Currency),
        Currency = e.Currency,
        OnDelivery = e.OnDelivery
    };

    private static PaymentAuthorised ToContract(PaymentAuthorisedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        Reference = e.Reference,
        Amount = PaymentAmounts.AtExponent(e.Amount, e.Currency),
        Currency = e.Currency,
        OnDelivery = e.OnDelivery
    };

    private static SupplementaryPaymentDeclined ToContract(PaymentDeclinedDomainEvent e, int sequence) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        Sequence = sequence,
        Reason = e.Reason
    };

    private static PaymentDeclined ToContract(PaymentDeclinedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        Reason = e.Reason
    };

    private static PaymentActionRequired ToContract(PaymentActionRequiredDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        Kind = e.Kind,
        ExpiresAt = e.ExpiresAt,
        Sequence = Optional(e.Sequence),
        Attempt = e.Sequence < 0 ? new PaymentIntentId(e.OrderId, e.Sequence).Attempt : null
    };

    private static PaymentAttemptEnded ToContract(PaymentAttemptEndedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        Attempt = e.Attempt
    };

    private static PaymentCaptured ToContract(PaymentCapturedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        Reference = e.Reference,
        Amount = PaymentAmounts.AtExponent(e.Amount, e.Currency),
        Currency = e.Currency,
        Channel = e.Channel,
        Sequence = Optional(e.Sequence),
        Returning = e.Returning > 0m ? PaymentAmounts.AtExponent(e.Returning, e.Currency) : null
    };

    private static PaymentCaptureFailed ToContract(PaymentCaptureFailedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        Reason = e.Reason,
        Sequence = Optional(e.Sequence)
    };

    private static PaymentReportedAfterCancellation ToContract(PaymentReportedAfterCancellationDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        Reference = e.Reference
    };

    private static PaymentRefunded ToContract(PaymentRefundedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        Reference = e.Reference,
        Amount = PaymentAmounts.AtExponent(e.Amount, e.Currency),
        Currency = e.Currency,
        RefundId = e.RefundId.Value,
        Channel = e.Channel,
        Sequence = Optional(e.Sequence),
        EndedAttempt = e.EndedAttempt,
        Lines = e.Lines is null
            ? null
            :
            [
                .. e.Lines.Select(l => new RefundedLine(
                    l.LineId,
                    l.Quantity,
                    PaymentAmounts.AtExponent(l.Amount, e.Currency)))
            ]
    };

    private static PaymentRefundFailed ToContract(PaymentRefundFailedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        RefundId = e.RefundId.Value,
        Reason = e.Reason,
        Sequence = Optional(e.Sequence),
        EndedAttempt = e.EndedAttempt
    };

    // A supplement's alone: below zero is a later attempt, which no contract numbers so (ADR-413).
    private static int? Optional(int sequence) => sequence > 0 ? sequence : null;
}
