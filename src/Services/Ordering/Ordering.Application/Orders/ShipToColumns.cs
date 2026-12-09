namespace Ordering.Application.Orders;

/// <summary>An order's buyer and whole shipping address, read from <c>ordering.Orders o</c> (ADR-286).</summary>
/// <remarks>The staff list's buyer (ADR-274) and Shipping's address read, in the order its view binds (ADR-290).</remarks>
internal static class ShipToColumns
{
    /// <summary>Indented to sit under a <c>SELECT</c>, each line but the last ending in a comma.</summary>
    public const string Select =
        """
            CustomerId     = o.CustomerId,
            Line1          = o.ShipToLine1,
            Line2          = o.ShipToLine2,
            City           = o.ShipToCity,
            PostalCode     = o.ShipToPostalCode,
            Country        = o.ShipToCountry,
            Apartment      = o.ShipToApartment,
            Entrance       = o.ShipToEntrance,
            Floor          = o.ShipToFloor,
            EntryCode      = o.ShipToEntryCode,
            CourierComment = o.ShipToCourierComment,
            LeaveAtDoor    = o.ShipToLeaveAtDoor,
            Latitude       = o.ShipToLatitude,
            Longitude      = o.ShipToLongitude
        """;
}
