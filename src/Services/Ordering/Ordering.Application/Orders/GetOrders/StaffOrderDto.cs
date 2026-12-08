using Ordering.Application.Orders.PlaceOrder;

namespace Ordering.Application.Orders.GetOrders;

/// <summary>One order as staff see it, its <c>ReviewReasons</c> empty where nothing is outstanding (§9.6).</summary>
/// <remarks><c>Buyer</c> is null without the second permission, and for an erased order (ADR-273).</remarks>
public sealed record StaffOrderDto(
    Guid OrderId,
    string Status,
    decimal Total,
    string Currency,
    int LineCount,
    DateTimeOffset PlacedAt,
    DateTimeOffset UpdatedAt,
    string? CancelReason,
    IReadOnlyList<string> ReviewReasons,
    OrderBuyerDto? Buyer);

/// <summary>All the personal data the list can show, in one member so that it is absent as one (ADR-273).</summary>
public sealed record OrderBuyerDto(Guid CustomerId, AddressDto ShippingAddress);
