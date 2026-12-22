using Common.Application;
using Common.Contracts.Payments.V1;
using Common.Domain;
using Payments.Domain.Intents.Events;
using Payments.Domain.Refunds.Events;

namespace Payments.Application.Integration;

/// <summary>§9.3's allow-list: a domain event not in <see cref="Registry"/> never reaches the bus (§5.5).</summary>
internal sealed class PaymentsIntegrationEventMapper : IIntegrationEventMapper
{
    // §3.2's Publishes column; each contract takes its MessageId and CorrelationId from here, not Stage (§9.1).
    private static readonly Dictionary<Type, Func<IDomainEvent, object>> Registry = new()
    {
        [typeof(PaymentAuthorisedDomainEvent)] = e => ToContract((PaymentAuthorisedDomainEvent)e),
        [typeof(PaymentDeclinedDomainEvent)] = e => ToContract((PaymentDeclinedDomainEvent)e),
        [typeof(PaymentActionRequiredDomainEvent)] = e => ToContract((PaymentActionRequiredDomainEvent)e),
        [typeof(PaymentCapturedDomainEvent)] = e => ToContract((PaymentCapturedDomainEvent)e),
        [typeof(PaymentCaptureFailedDomainEvent)] = e => ToContract((PaymentCaptureFailedDomainEvent)e),
        [typeof(PaymentRefundedDomainEvent)] = e => ToContract((PaymentRefundedDomainEvent)e),
        [typeof(PaymentRefundFailedDomainEvent)] = e => ToContract((PaymentRefundFailedDomainEvent)e),
        [typeof(PaymentReportedAfterCancellationDomainEvent)] =
            e => ToContract((PaymentReportedAfterCancellationDomainEvent)e)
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
        ExpiresAt = e.ExpiresAt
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
        Channel = e.Channel
    };

    private static PaymentCaptureFailed ToContract(PaymentCaptureFailedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        Reason = e.Reason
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
        Reason = e.Reason
    };
}
