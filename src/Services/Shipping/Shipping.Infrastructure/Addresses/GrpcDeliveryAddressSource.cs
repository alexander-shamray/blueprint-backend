using System.Globalization;
using Grpc.Core;
using Ordering.Delivery.V1;
using Shipping.Application.Addresses;
using Shipping.Application.Carrier;
using Shipping.Domain.Shipments;

namespace Shipping.Infrastructure.Addresses;

/// <summary>The client half of ADR-052's read; every status it maps is that record's table.</summary>
/// <remarks>A transient outcome escapes as <see cref="RpcException"/> for the worker's backoff.</remarks>
internal sealed class GrpcDeliveryAddressSource(
    DeliveryAddresses.DeliveryAddressesClient addresses,
    AddressMetrics metrics) : IDeliveryAddressSource
{
    public async Task<AddressLookup> GetAsync(OrderId orderId, CancellationToken ct)
    {
        GetDeliveryAddressReply reply;

        try
        {
            reply = await addresses.GetAsync(
                new GetDeliveryAddressRequest { OrderId = orderId.Value.ToString() },
                cancellationToken: ct);
        }
        catch (RpcException e) when (e.StatusCode == StatusCode.NotFound)
        {
            // One terminal answer for every case Ordering folds into NotFound (ADR-052).
            return new AddressLookup.NoSuchOrder();
        }
        catch (RpcException e) when (e.StatusCode is StatusCode.Unauthenticated or StatusCode.PermissionDenied)
        {
            metrics.Refused();

            throw new AddressSourceRefusedException(
                $"Ordering refused this host's token with {e.StatusCode} (ADR-052).",
                e);
        }
        catch (RpcException e) when (e.Status.DebugException is AddressSourceRefusedException refused)
        {
            // Grpc.Net.Client reports GrantCheckedTokenCache's refusal as Internal; it was counted there.
            throw refused;
        }
        catch (RpcException e) when (e.StatusCode == StatusCode.Cancelled && ct.IsCancellationRequested)
        {
            // The caller's own cancel, so a host stop ends the worker cancelled rather than faulting it.
            throw new OperationCanceledException(e.Message, e, ct);
        }

        // Bounded before a row is written, since a failed insert's error would quote an address.
        return new AddressLookup.Found(
            new DeliveryAddress(
                Required(reply.Line1, AddressLimits.MaxLineLength, "line1"),
                Optional(reply.Line2, AddressLimits.MaxLineLength, "line2"),
                Required(reply.City, AddressLimits.MaxCityLength, "city"),
                Required(reply.PostCode, AddressLimits.MaxPostalCodeLength, "post_code"),
                Country(reply.Country))
            {
                Details = Details(reply)
            },
            Customer(reply.CustomerId));

        static DeliveryDetails Details(GetDeliveryAddressReply reply) =>
            new(
                Optional(reply.Apartment, AddressLimits.MaxUnitLength, "apartment"),
                Optional(reply.Entrance, AddressLimits.MaxUnitLength, "entrance"),
                Optional(reply.Floor, AddressLimits.MaxUnitLength, "floor"),
                Optional(reply.EntryCode, AddressLimits.MaxEntryCodeLength, "entry_code"),
                Optional(reply.CourierComment, AddressLimits.MaxCourierCommentLength, "courier_comment"),
                reply.LeaveAtDoor,
                Pair(reply) ? Degrees(reply.Latitude, AddressLimits.MaxLatitude, "latitude") : null,
                Pair(reply) ? Degrees(reply.Longitude, AddressLimits.MaxLongitude, "longitude") : null);

        // The field, never the value: §13.4's redactor cannot see an address interpolated into a message.
        static string Bounded(string value, int maxLength, string field) =>
            value.Length <= maxLength
                ? value
                : throw new InvalidOperationException($"Ordering answered with a {field} longer than {maxLength}.");

        // proto3 has no null string, so an absent part arrives as "" and is kept as the absence it is.
        static string? Optional(string value, int maxLength, string field) =>
            value.Length == 0 ? null : Bounded(value, maxLength, field);

        // Half a pair is no place, and the table's check would refuse it after the read was spent (ADR-290).
        static bool Pair(GetDeliveryAddressReply reply) =>
            (reply.Latitude.Length == 0) == (reply.Longitude.Length == 0)
                ? reply.Latitude.Length > 0
                : throw new InvalidOperationException("Ordering answered with half a pair of coordinates.");

        // Ordering's column's scale, so the copy stores what the order holds rather than a rounding of it.
        static decimal Degrees(string value, decimal max, string field) =>
            decimal.TryParse(
                value,
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out decimal degrees) &&
            Math.Abs(degrees) <= max &&
            degrees.Scale <= AddressLimits.CoordinateScale
                ? degrees
                : throw new InvalidOperationException(
                    $"Ordering answered with a {field} that is not degrees within {max} at a scale of at most " +
                    $"{AddressLimits.CoordinateScale}.");

        // Address.Of refuses a blank one, so a blank reply is no address.
        static string Required(string value, int maxLength, string field) =>
            string.IsNullOrWhiteSpace(value)
                ? throw new InvalidOperationException($"Ordering answered with an empty {field}.")
                : Bounded(value, maxLength, field);

        // The form Address.Of stores; a shorter one would be padded into a different code.
        static string Country(string value) =>
            value.Length == AddressLimits.CountryLength && value.All(char.IsAsciiLetterUpper)
                ? value
                : throw new InvalidOperationException(
                    $"Ordering answered with a country that is not {AddressLimits.CountryLength} upper-case ASCII " +
                    "letters.");

        // The key erasure deletes by (ADR-052), so an empty one would hide the address from it.
        static Guid Customer(string value) =>
            Guid.TryParse(value, out Guid customer) && customer != Guid.Empty
                ? customer
                : throw new InvalidOperationException("Ordering answered with an empty or malformed customer_id.");
    }
}
