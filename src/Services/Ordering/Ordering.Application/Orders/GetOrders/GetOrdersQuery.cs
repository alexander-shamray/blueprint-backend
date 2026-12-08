using Common.Application;

namespace Ordering.Application.Orders.GetOrders;

/// <summary>Staff's list of every customer's orders, newest first and cursor-paginated as §6.5 requires.</summary>
/// <remarks>No customer is a field here: the list names an order, never a subject (§11.4, ADR-274).</remarks>
public sealed record GetOrdersQuery(
    string? Cursor,
    int Limit,
    string? Status = null,
    DateTimeOffset? PlacedFrom = null,
    DateTimeOffset? PlacedBefore = null,
    bool? Review = null,
    Guid? OrderId = null)
    : IQuery<CursorPage<StaffOrderDto>>;
