using Common.Application;
using FluentValidation;
using Web.Bff.Persistence;

namespace Web.Bff.Addresses;

/// <summary>One of the caller's saved delivery addresses, as it is sent and as it is read back (E.6.12).</summary>
/// <remarks>
/// The first five fields are the order request's own, so a client prefills the checkout by copying them across; the
/// rest are ADR-272's delivery details. The subject is never a member: it is the principal's (§11.4).
/// </remarks>
public sealed record SavedAddress(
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
    /// <summary>Trimmed, an empty optional part absent and the country upper case, as the order stores an address,
    /// and a coordinate rounded to what the column keeps.</summary>
    public SavedAddress Normalised() =>
        new(
            Line1.Trim(),
            Optional(Line2),
            City.Trim(),
            PostalCode.Trim(),
            Country.ToUpperInvariant(),
            Optional(Apartment),
            Optional(Entrance),
            Optional(Floor),
            Optional(EntryCode),
            Optional(CourierComment),
            LeaveAtDoor,
            Rounded(Latitude),
            Rounded(Longitude));

    private static string? Optional(string? part) => string.IsNullOrWhiteSpace(part) ? null : part.Trim();

    private static decimal? Rounded(decimal? degrees) =>
        degrees is { } value ? Math.Round(value, AddressLimits.CoordinateScale) : null;
}

/// <summary>An address with the id its customer's client gave it.</summary>
public sealed record AddressBookEntry(Guid Id, SavedAddress Address);

/// <summary>The caller's whole book, the latest saved first; bounded, so it is not paged (ADR-272).</summary>
public sealed record AddressBook(IReadOnlyList<AddressBookEntry> Addresses);

/// <summary>§6.4's validator, which the endpoint calls itself because this host has no command pipeline.</summary>
/// <remarks>
/// Presence, an alpha-2 code's shape, the order's widths and text rule, and no postcode format (ADR-107, ADR-213);
/// each detail is optional (ADR-272). A message never repeats a value: an address is not an exception's text.
/// </remarks>
internal sealed class SavedAddressValidator : AbstractValidator<SavedAddress>
{
    private const decimal MaxLatitude = 90;

    private const decimal MaxLongitude = 180;

    public SavedAddressValidator()
    {
        RuleFor(x => x.Line1).NotEmpty().MaximumLength(AddressLimits.Line1MaxLength).Must(BeVisibleText);
        RuleFor(x => x.Line2).MaximumLength(AddressLimits.Line2MaxLength).Must(BeVisibleText);
        RuleFor(x => x.City).NotEmpty().MaximumLength(AddressLimits.CityMaxLength).Must(BeVisibleText);
        RuleFor(x => x.PostalCode).NotEmpty().MaximumLength(AddressLimits.PostalCodeMaxLength).Must(BeVisibleText);

        // NotEmpty first, because Matches skips null; \z, because .NET's $ matches before a trailing newline.
        RuleFor(x => x.Country).NotEmpty().Matches(@"^[A-Za-z]{2}\z");

        RuleFor(x => x.Apartment).MaximumLength(AddressLimits.UnitMaxLength).Must(BeVisibleText);
        RuleFor(x => x.Entrance).MaximumLength(AddressLimits.UnitMaxLength).Must(BeVisibleText);
        RuleFor(x => x.Floor).MaximumLength(AddressLimits.UnitMaxLength).Must(BeVisibleText);
        RuleFor(x => x.EntryCode).MaximumLength(AddressLimits.EntryCodeMaxLength).Must(BeVisibleText);
        RuleFor(x => x.CourierComment).MaximumLength(AddressLimits.CourierCommentMaxLength).Must(BeVisibleText);

        // Must, not InclusiveBetween, whose message repeats the value. Half a pair is no place.
        RuleFor(x => x.Latitude)
            .Must(degrees => degrees is null || Math.Abs(degrees.Value) <= MaxLatitude)
            .WithMessage("A latitude is between -90 and 90 degrees.");
        RuleFor(x => x.Longitude)
            .Must(degrees => degrees is null || Math.Abs(degrees.Value) <= MaxLongitude)
            .WithMessage("A longitude is between -180 and 180 degrees.")
            .Must((address, degrees) => degrees.HasValue == address.Latitude.HasValue)
            .WithMessage("A latitude and a longitude are sent together or not at all.");
    }

    // The order's own text rule, so an address that saves is still one an order accepts (ADR-213).
    private static bool BeVisibleText(string? part) =>
        string.IsNullOrWhiteSpace(part) || ThirdPartyText.Recordable(part, int.MaxValue);
}
