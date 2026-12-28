using Common.Contracts.Catalog.V1;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Receipts.V1;
using Common.Contracts.Shipping.V1;

namespace BffReplay;

/// <summary>ADR-051's events, each version the projection's queues bind (ADR-329, ADR-335, ADR-366, ADR-415), and
/// all it replays.</summary>
public static class ReplayedEvents
{
    public static readonly IReadOnlyList<Type> Types =
    [
        typeof(OrderPlaced),
        typeof(OrderConfirmed),
        typeof(OrderAmended),
        typeof(OrderPacked),
        typeof(OrderAmendmentProposed),
        typeof(OrderAmendmentAccepted),
        typeof(OrderAmendmentClosed),
        typeof(OrderPriceHoldExtended),
        typeof(OrderPriceProposed),
        typeof(OrderPriceProposalClosed),
        typeof(OrderRepriced),
        typeof(OrderCancelled),
        typeof(PaymentAuthorised),
        typeof(PaymentActionRequired),
        typeof(PaymentCaptured),
        typeof(PaymentRefunded),
        typeof(ShipmentDispatched),
        typeof(ShipmentDelivered),
        typeof(ReceiptIssued),
        typeof(ProductPublished)
    ];

    /// <summary>The queue that binds a type, since any other would park it as skipped.</summary>
    public static string QueueOf(Type type)
    {
        if (type == typeof(OrderPacked))
            return Replay.PackingsQueue;

        if (type == typeof(ReceiptIssued))
            return Replay.ReceiptsQueue;

        return type == typeof(OrderAmendmentProposed) ||
            type == typeof(OrderAmendmentAccepted) ||
            type == typeof(OrderAmendmentClosed) ||
            type == typeof(OrderPriceHoldExtended) ||
            type == typeof(OrderPriceProposed) ||
            type == typeof(OrderPriceProposalClosed) ||
            type == typeof(OrderRepriced)
                ? Replay.AmendmentsQueue
                : Replay.Queue;
    }

    /// <summary>The share a publisher owns, by the namespace its name gives, in every version (§9.2).</summary>
    public static IReadOnlyList<Type> PublishedBy(Publisher publisher) =>
        [.. Types.Where(type => type.Namespace!.StartsWith(publisher.ContractNamespace, StringComparison.Ordinal))];
}
