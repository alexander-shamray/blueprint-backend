using Common.Application;
using Common.Contracts.Receipts.V1;
using Common.Domain;
using Receipts.Domain.Documents;
using Receipts.Domain.Documents.Events;

namespace Receipts.Application.Integration;

/// <summary>
/// §9.3's allow-list for Receipts. §5.5 states the principle — never publish a
/// domain event to the bus — and one absent from <see cref="Registry"/> never reaches it.
/// </summary>
internal sealed class ReceiptsIntegrationEventMapper : IIntegrationEventMapper
{
    // §3.2's Publishes column.
    private static readonly Dictionary<Type, Func<IDomainEvent, object>> Registry = new()
    {
        [typeof(ReceiptIssuedDomainEvent)] = e => ToContract((ReceiptIssuedDomainEvent)e),
        [typeof(ReceiptFailedDomainEvent)] = e => ToContract((ReceiptFailedDomainEvent)e)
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

    private static ReceiptIssued ToContract(ReceiptIssuedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        ReceiptId = e.ReceiptId.Value,
        Kind = Kind(e.Kind)
    };

    private static ReceiptFailed ToContract(ReceiptFailedDomainEvent e) => new()
    {
        MessageId = Guid.CreateVersion7(),
        CorrelationId = e.OrderId.Value,
        OccurredAt = e.OccurredAt,
        OrderId = e.OrderId.Value,
        ReceiptId = e.ReceiptId.Value,
        Kind = Kind(e.Kind),
        Outcome = e.Outcome switch
        {
            ReceiptState.Refused => ReceiptOutcomes.Refused,
            ReceiptState.Abandoned => ReceiptOutcomes.Abandoned,
            _ => throw new InvalidOperationException($"{e.Outcome} is no failure.")
        }
    };

    private static string Kind(ReceiptKind kind) => kind switch
    {
        ReceiptKind.Sale => ReceiptKinds.Sale,
        ReceiptKind.Refund => ReceiptKinds.Refund,
        _ => throw new InvalidOperationException($"{kind} has no name on the contract.")
    };
}
