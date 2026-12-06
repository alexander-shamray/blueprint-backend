using Common.Contracts.Catalog.V1;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Payments.V1;
using Common.Contracts.Shipping.V1;

namespace BffReplay;

/// <summary>ADR-051's events, ten by ADR-257: what <c>bff-order-events</c> binds, the only rows replayed.</summary>
public static class ReplayedEvents
{
    public static readonly IReadOnlyList<Type> Types =
    [
        typeof(OrderPlaced),
        typeof(OrderConfirmed),
        typeof(OrderCancelled),
        typeof(PaymentAuthorised),
        typeof(PaymentActionRequired),
        typeof(PaymentCaptured),
        typeof(PaymentRefunded),
        typeof(ShipmentDispatched),
        typeof(ShipmentDelivered),
        typeof(ProductPublished)
    ];

    /// <summary>The share a publisher owns, selected by the contract namespace its name gives (§9.2).</summary>
    public static IReadOnlyList<Type> PublishedBy(Publisher publisher) =>
        [.. Types.Where(type => type.Namespace == publisher.ContractNamespace)];
}
