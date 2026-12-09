namespace Shipping.Application.Carrier;

/// <summary>
/// All the carrier is shown besides the shipment's and the order's ids; <c>Order.ShippingAddress</c> holds no name.
/// </summary>
public sealed record DeliveryAddress(string Line1, string? Line2, string City, string PostalCode, string Country)
{
    /// <summary>The apartment, the door and the comment for the courier (ADR-290).</summary>
    public DeliveryDetails Details { get; init; } = DeliveryDetails.None;
}
