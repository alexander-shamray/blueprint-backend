using Common.Contracts.Catalog.V1;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Payments.V1;
using Common.Contracts.Shipping.V1;
using V2 = Common.Contracts.Ordering.V2;

namespace BffReplay;

/// <summary>ADR-051's events, ten by ADR-257, in each version <c>bff-order-events</c> binds: all it replays.</summary>
public static class ReplayedEvents
{
    public static readonly IReadOnlyList<Type> Types =
    [
        typeof(OrderPlaced),
        typeof(V2.OrderPlaced),
        typeof(OrderConfirmed),
        typeof(V2.OrderConfirmed),
        typeof(OrderCancelled),
        typeof(PaymentAuthorised),
        typeof(PaymentActionRequired),
        typeof(PaymentCaptured),
        typeof(PaymentRefunded),
        typeof(ShipmentDispatched),
        typeof(ShipmentDelivered),
        typeof(ProductPublished)
    ];

    /// <summary>The share a publisher owns, selected by the namespace its name gives, in every version (§9.2).</summary>
    public static IReadOnlyList<Type> PublishedBy(Publisher publisher) =>
        [.. Types.Where(type => type.Namespace!.StartsWith(publisher.ContractNamespace, StringComparison.Ordinal))];
}
