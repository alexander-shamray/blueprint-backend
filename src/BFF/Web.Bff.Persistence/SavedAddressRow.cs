namespace Web.Bff.Persistence;

/// <summary>One address of a customer's address book, kept as the checkout's prefill (ADR-107, ADR-272).</summary>
/// <remarks>
/// Written and read through SQL, never through this type, which exists to define the table (§7.2). The row is
/// personal data with no window: the customer replaces or deletes it, and so does any erasure it was not saved under.
/// </remarks>
public sealed class SavedAddressRow
{
    public Guid CustomerId { get; private set; }

    /// <summary>The client's own id for the address, unique to its customer and to nobody else (ADR-272).</summary>
    public Guid AddressId { get; private set; }

    public string Line1 { get; private set; } = string.Empty;

    public string? Line2 { get; private set; }

    public string City { get; private set; } = string.Empty;

    public string PostalCode { get; private set; } = string.Empty;

    public string Country { get; private set; } = string.Empty;

    public string? Apartment { get; private set; }

    public string? Entrance { get; private set; }

    public string? Floor { get; private set; }

    public string? EntryCode { get; private set; }

    public string? CourierComment { get; private set; }

    public bool LeaveAtDoor { get; private set; }

    public decimal? Latitude { get; private set; }

    public decimal? Longitude { get; private set; }

    public DateTimeOffset SavedAt { get; private set; }

    /// <summary>The erasure requests the address was saved under, as a JSON array; each keeps it (ADR-135).</summary>
    public string ErasedUnder { get; private set; } = "[]";
}
