using Common.Domain;

namespace Ordering.Domain.Common;

/// <summary>What a courier needs beyond an <see cref="Address"/>'s street, each part optional (ADR-286).</summary>
/// <remarks>
/// The widths equal the BFF's <c>AddressLimits</c>, copied because §4.2 lets neither reach the other, so a saved
/// address is one an order accepts (ADR-272, ADR-286). A floor is text, since it is "ground" as often as a number.
/// </remarks>
public sealed record DeliveryDetails
{
    /// <summary>The apartment's, the entrance's and the floor's alike.</summary>
    public const int UnitMaxLength = 20;

    public const int EntryCodeMaxLength = 50;

    public const int CourierCommentMaxLength = 500;

    /// <summary>A millionth of a degree, about a tenth of a metre.</summary>
    public const int CoordinateScale = 6;

    /// <summary>The scale and a longitude's three whole digits.</summary>
    public const int CoordinatePrecision = 9;

    public const decimal MaxLatitude = 90;

    public const decimal MaxLongitude = 180;

    public string? Apartment { get; }
    public string? Entrance { get; }
    public string? Floor { get; }
    public string? EntryCode { get; }
    public string? CourierComment { get; }
    public bool LeaveAtDoor { get; }
    public decimal? Latitude { get; }
    public decimal? Longitude { get; }

    /// <summary>An address with no details, which is also what an erasure leaves (§11.7).</summary>
    public static DeliveryDetails None { get; } = new(null, null, null, null, null, false, null, null);

    private DeliveryDetails(
        string? apartment,
        string? entrance,
        string? floor,
        string? entryCode,
        string? courierComment,
        bool leaveAtDoor,
        decimal? latitude,
        decimal? longitude)
    {
        Apartment = apartment;
        Entrance = entrance;
        Floor = floor;
        EntryCode = entryCode;
        CourierComment = courierComment;
        LeaveAtDoor = leaveAtDoor;
        Latitude = latitude;
        Longitude = longitude;
    }

    public static DeliveryDetails Of(
        string? apartment = null,
        string? entrance = null,
        string? floor = null,
        string? entryCode = null,
        string? courierComment = null,
        bool leaveAtDoor = false,
        decimal? latitude = null,
        decimal? longitude = null)
    {
        // Half a pair is no place, and a message never repeats the value: an address is not an exception's text.
        if (latitude.HasValue != longitude.HasValue)
            throw new DomainException("A latitude and a longitude are given together or not at all.");

        if (latitude is { } north && Math.Abs(north) > MaxLatitude)
            throw new DomainException("A latitude is between -90 and 90 degrees.");

        if (longitude is { } east && Math.Abs(east) > MaxLongitude)
            throw new DomainException("A longitude is between -180 and 180 degrees.");

        // Rounded to what the column keeps, so the event the order raises carries what the row holds.
        return new DeliveryDetails(
            Optional(apartment),
            Optional(entrance),
            Optional(floor),
            Optional(entryCode),
            Optional(courierComment),
            leaveAtDoor,
            Rounded(latitude),
            Rounded(longitude));
    }

    // A blank part is the absence of one, as Address.Of treats a second line.
    private static string? Optional(string? part) => string.IsNullOrWhiteSpace(part) ? null : part.Trim();

    // Math.Round's default, as the BFF rounds a saved one, so a copied address reads back as it was saved.
    private static decimal? Rounded(decimal? degrees) =>
        degrees is { } value ? Math.Round(value, CoordinateScale) : null;
}
