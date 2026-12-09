namespace Shipping.Application.Carrier;

/// <summary>The contact table's widths, which the address adapter enforces before a row is written.</summary>
public static class AddressLimits
{
    public const int MaxLineLength = 200;

    public const int MaxCityLength = 100;

    public const int MaxPostalCodeLength = 32;

    /// <summary>ISO 3166-1 alpha-2: exactly this many letters.</summary>
    public const int CountryLength = 2;

    /// <summary>The apartment's, the entrance's and the floor's alike, as Ordering's <c>DeliveryDetails</c> holds
    /// them (ADR-286); copied, since §4.2 lets neither service reach the other.</summary>
    public const int MaxUnitLength = 20;

    public const int MaxEntryCodeLength = 50;

    public const int MaxCourierCommentLength = 500;

    /// <summary>A millionth of a degree, the scale Ordering rounds a coordinate to.</summary>
    public const int CoordinateScale = 6;

    /// <summary>The scale and a longitude's three whole digits.</summary>
    public const int CoordinatePrecision = 9;

    public const decimal MaxLatitude = 90;

    public const decimal MaxLongitude = 180;
}
