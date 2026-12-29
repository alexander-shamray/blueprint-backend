using Common.Application;
using Ordering.Application.Orders.Pricing;
using Ordering.Domain.Common;

namespace Ordering.Application.Orders.PlaceOrder;

/// <summary>Place an order (§6.4), returning its id.</summary>
/// <remarks>No <c>CustomerId</c>: the subject is the principal's (§11.4). Idempotent, as §8.5 says why.</remarks>
/// <param name="Substitution">A <see cref="SubstitutionPolicies"/> code, or null for its default (ADR-334).</param>
/// <param name="QuotedTotal">What the customer was shown; an order that costs more is refused (ADR-345).</param>
/// <param name="CartVersion">The cart these items are; refused if it has moved, and emptied if not (ADR-349).</param>
public sealed record PlaceOrderCommand(
    Guid CommandId,
    IReadOnlyList<PlaceOrderItem> Items,
    AddressDto ShippingAddress,
    string Currency,
    string? Substitution = null,
    IReadOnlyList<string>? Codes = null,
    decimal? Tip = null,
    decimal? QuotedTotal = null,
    decimal? QuotedUpperBound = null,
    long? CartVersion = null,
    string? PaymentChannel = null) : ICommand<Result<Guid>>, IIdempotentCommand, IOrderContent
{
    /// <summary>Declared rather than read off the type name, so a rename cannot change a live key (§8.5).</summary>
    public static string OperationName => "ordering.order.place";
}

/// <summary>A quantity in the product's unit, a multiple of its step the pricer judges (ADR-311).</summary>
/// <param name="LocationId">Where it must be filled from, or null for Inventory's own choice (ADR-358).</param>
public sealed record PlaceOrderItem(Guid ProductId, decimal Quantity, Guid? LocationId = null);

/// <summary>The wire shape of an address, since <see cref="Address"/>'s factory throws on bad input.</summary>
/// <remarks>Member for member the BFF's saved address, so a client copies one across; the details are optional
/// (ADR-286).</remarks>
public sealed record AddressDto(
    string Line1,
    string? Line2,
    string City,
    string PostalCode,
    string Country,
    string? Apartment = null,
    string? Entrance = null,
    string? Floor = null,
    string? EntryCode = null,
    string? CourierComment = null,
    bool LeaveAtDoor = false,
    decimal? Latitude = null,
    decimal? Longitude = null)
{
    /// <summary>Called after validation; the factory's guards still run, as a backstop (§5.3).</summary>
    public Address ToDomain() =>
        Address.Of(
            Line1,
            Line2,
            City,
            PostalCode,
            Country,
            DeliveryDetails.Of(
                Apartment,
                Entrance,
                Floor,
                EntryCode,
                CourierComment,
                LeaveAtDoor,
                Latitude,
                Longitude));
}
