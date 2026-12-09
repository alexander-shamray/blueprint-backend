using System.Text.Json;
using System.Text.Json.Serialization;
using Ordering.Domain.Common;

namespace Ordering.Infrastructure.Persistence;

/// <summary>§5.3's <c>Address</c> on the <c>Local</c> lane, carried by <c>OrderConfirmedDomainEvent</c>.</summary>
/// <remarks>
/// Read through <see cref="Address.Of"/>, on <see cref="MoneyJsonConverter"/>'s terms, except the erased shape, which
/// reads back as <see cref="Address.Erased"/>.
/// </remarks>
internal sealed class AddressJsonConverter : JsonConverter<Address>
{
    public override Address Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException($"Expected an object for {nameof(Address)}, found {reader.TokenType}.");

        string? line1 = null;
        string? line2 = null;
        string? city = null;
        string? postalCode = null;
        string? country = null;

        // A payload written before the details existed has none, which is what it described (ADR-286).
        DeliveryDetails details = DeliveryDetails.None;

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName)
                continue;

            string property = reader.GetString()!;
            reader.Read();

            // Ordinal, and an unknown value skipped whole, as in MoneyJsonConverter.
            if (property == nameof(Address.Line1))
                line1 = reader.GetString();
            else if (property == nameof(Address.Line2))
                line2 = reader.GetString();
            else if (property == nameof(Address.City))
                city = reader.GetString();
            else if (property == nameof(Address.PostalCode))
                postalCode = reader.GetString();
            else if (property == nameof(Address.Country))
                country = reader.GetString();
            else if (property == nameof(Address.Details))
                details = ReadDetails(ref reader);
            else
                reader.Skip();
        }

        // Line2 is optional on the domain type, so a payload without it is complete.
        if (line1 is null || city is null || postalCode is null || country is null)
        {
            throw new JsonException(
                $"An {nameof(Address)} payload needs {nameof(Address.Line1)}, {nameof(Address.City)}, " +
                $"{nameof(Address.PostalCode)} and {nameof(Address.Country)}. A row written before a " +
                "rename is the likely cause (§9.4).");
        }

        // An order erased mid-saga still confirms, and Of would refuse its blank lines (§11.7).
        Address erased = Address.Erased;
        if ((line1, line2, city, postalCode, country) ==
            (erased.Line1, erased.Line2, erased.City, erased.PostalCode, erased.Country))
        {
            return erased;
        }

        return Address.Of(line1, line2, city, postalCode, country, details);
    }

    public override void Write(Utf8JsonWriter writer, Address value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString(nameof(Address.Line1), value.Line1);

        // Written even when null, so the payload states the absence (§9.2).
        writer.WriteString(nameof(Address.Line2), value.Line2);
        writer.WriteString(nameof(Address.City), value.City);
        writer.WriteString(nameof(Address.PostalCode), value.PostalCode);
        writer.WriteString(nameof(Address.Country), value.Country);

        DeliveryDetails details = value.Details;
        writer.WriteStartObject(nameof(Address.Details));
        writer.WriteString(nameof(DeliveryDetails.Apartment), details.Apartment);
        writer.WriteString(nameof(DeliveryDetails.Entrance), details.Entrance);
        writer.WriteString(nameof(DeliveryDetails.Floor), details.Floor);
        writer.WriteString(nameof(DeliveryDetails.EntryCode), details.EntryCode);
        writer.WriteString(nameof(DeliveryDetails.CourierComment), details.CourierComment);
        writer.WriteBoolean(nameof(DeliveryDetails.LeaveAtDoor), details.LeaveAtDoor);
        WriteDegrees(writer, nameof(DeliveryDetails.Latitude), details.Latitude);
        WriteDegrees(writer, nameof(DeliveryDetails.Longitude), details.Longitude);
        writer.WriteEndObject();

        writer.WriteEndObject();
    }

    /// <summary>Read through <see cref="DeliveryDetails.Of"/>, so a payload holding half a pair is refused.</summary>
    private static DeliveryDetails ReadDetails(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException($"Expected an object for {nameof(DeliveryDetails)}, found {reader.TokenType}.");

        string? apartment = null;
        string? entrance = null;
        string? floor = null;
        string? entryCode = null;
        string? courierComment = null;
        bool leaveAtDoor = false;
        decimal? latitude = null;
        decimal? longitude = null;

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName)
                continue;

            string property = reader.GetString()!;
            reader.Read();

            if (property == nameof(DeliveryDetails.Apartment))
                apartment = reader.GetString();
            else if (property == nameof(DeliveryDetails.Entrance))
                entrance = reader.GetString();
            else if (property == nameof(DeliveryDetails.Floor))
                floor = reader.GetString();
            else if (property == nameof(DeliveryDetails.EntryCode))
                entryCode = reader.GetString();
            else if (property == nameof(DeliveryDetails.CourierComment))
                courierComment = reader.GetString();
            else if (property == nameof(DeliveryDetails.LeaveAtDoor))
                leaveAtDoor = reader.GetBoolean();
            else if (property == nameof(DeliveryDetails.Latitude))
                latitude = ReadDegrees(ref reader);
            else if (property == nameof(DeliveryDetails.Longitude))
                longitude = ReadDegrees(ref reader);
            else
                reader.Skip();
        }

        return DeliveryDetails.Of(
            apartment,
            entrance,
            floor,
            entryCode,
            courierComment,
            leaveAtDoor,
            latitude,
            longitude);
    }

    private static decimal? ReadDegrees(ref Utf8JsonReader reader) =>
        reader.TokenType == JsonTokenType.Null ? null : reader.GetDecimal();

    private static void WriteDegrees(Utf8JsonWriter writer, string name, decimal? degrees)
    {
        if (degrees is { } value)
            writer.WriteNumber(name, value);
        else
            writer.WriteNull(name);
    }
}
