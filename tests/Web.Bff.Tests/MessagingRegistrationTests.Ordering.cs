// Removed with: Ordering
using Common.Contracts.Catalog.V1;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Receipts.V1;
using Common.Contracts.Shipping.V1;

namespace Web.Bff.Tests;

public sealed partial class MessagingRegistrationTests
{
    /// <summary>ADR-051's events in every version consumed, the BFF's row in §3.2's Consumes column.</summary>
    public static readonly Type[] Consumed =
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

    /// <summary>ADR-305's renames, in the Consumes cell too, on a queue of their own that no replay sends to.</summary>
    public static readonly Type[] Renames = [typeof(ProductRenamed)];

    /// <summary>What the projection's queues consume, less the renames.</summary>
    public static Type[] RegisteredProjectionEvents()
    {
        List<Type> erasure = [];
        AddErasureEvents(erasure);

        return [.. RegisteredEvents().Except(erasure).Except(Renames)];
    }

    static partial void AddOrderEvents(List<Type> events) => events.AddRange([.. Consumed, .. Renames]);
}
