namespace Notifications.Application.Contacts;

/// <summary>A stored contact and the instant it was fetched, which ADR-052's freshness is read against.</summary>
public sealed record ContactRecord(string? Email, string? Locale, string? Number, DateTimeOffset FetchedAt)
{
    /// <summary>The row as the owner's answer, for a pass that serves it.</summary>
    public ContactLookup.Found ToContact() => new(Email, Locale, Number);

    public override string ToString() => nameof(ContactRecord);
}
