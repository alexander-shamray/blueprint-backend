namespace Web.Bff.Persistence;

/// <summary>The saved address's column widths, read by the configuration and by the request's validator.</summary>
/// <remarks>
/// The address's own widths equal what the order's validator admits, copied because §4.2 lets the BFF reach no
/// service type, so an address that saves is one an order accepts (ADR-107); the delivery details' are ADR-272's.
/// </remarks>
public static class AddressLimits
{
    public const int Line1MaxLength = 200;

    public const int Line2MaxLength = 200;

    public const int CityMaxLength = 100;

    public const int PostalCodeMaxLength = 20;

    /// <summary>ISO 3166-1 alpha-2's code length.</summary>
    public const int CountryLength = 2;

    /// <summary>The apartment's, the entrance's and the floor's alike: each is a short label, not a number.</summary>
    public const int UnitMaxLength = 20;

    public const int EntryCodeMaxLength = 50;

    public const int CourierCommentMaxLength = 500;

    /// <summary>A millionth of a degree is about a tenth of a metre, which is past what a door needs.</summary>
    public const int CoordinateScale = 6;

    /// <summary>The scale and a longitude's three whole digits.</summary>
    public const int CoordinatePrecision = 9;

    /// <summary>How many addresses a customer keeps, so no caller grows the table without end (ADR-272).</summary>
    public const int MaxPerCustomer = 20;
}
