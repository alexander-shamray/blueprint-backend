using System.Data;
using Common.Application;
using Dapper;

namespace Ordering.Application.Orders.GetDeliveryAddress;

/// <summary>§6.5's read of where one order ships, for the worker ADR-052 gives the read to.</summary>
/// <remarks>No order, a cancelled one and an erased address all answer <c>null</c>, as ADR-052 decides.</remarks>
public sealed class GetDeliveryAddressHandler(IDbConnectionFactory connections)
    : IQueryHandler<GetDeliveryAddressQuery, DeliveryAddressView?>
{
    // Compared as text, since §7.2 persists the status by name. In the view's order, which Dapper binds by.
    private const string Sql =
        """
        SELECT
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
        FROM ordering.Orders o
        WHERE o.Id = @OrderId
            AND o.Status <> 'Cancelled';
        """;

    public async Task<DeliveryAddressView?> HandleAsync(GetDeliveryAddressQuery query, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        DeliveryAddressView? address = await connection.QuerySingleOrDefaultAsync<DeliveryAddressView>(
            new CommandDefinition(Sql, new { query.OrderId }, cancellationToken: ct));

        // An erased address leaves the row with nothing to ship to, which is an absence (§11.7, ADR-052).
        return string.IsNullOrWhiteSpace(address?.Line1) ? null : address;
    }
}
