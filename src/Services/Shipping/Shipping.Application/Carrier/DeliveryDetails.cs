namespace Shipping.Application.Carrier;

/// <summary>What the courier is told beyond the street, as the order stores it (ADR-286, ADR-290).</summary>
/// <remarks>A latitude and a longitude come together or not at all, as the order holds them (ADR-286).</remarks>
public sealed record DeliveryDetails(
    string? Apartment,
    string? Entrance,
    string? Floor,
    string? EntryCode,
    string? CourierComment,
    bool LeaveAtDoor,
    decimal? Latitude,
    decimal? Longitude)
{
    /// <summary>An order placed without them, and every row stored before ADR-290.</summary>
    public static DeliveryDetails None { get; } = new(null, null, null, null, null, false, null, null);
}
