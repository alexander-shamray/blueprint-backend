namespace Notifications.Application.Contacts;

/// <summary>The owner's answer about one customer (ADR-052).</summary>
public abstract record ContactLookup
{
    private ContactLookup()
    {
    }

    /// <summary>A proved mailbox, number or both, and a language tag where held; its text names none (§13.4).</summary>
    /// <remarks>
    /// A null <c>Email</c> is no proved mailbox, found by the number alone (ADR-313); a null <c>Number</c> was not
    /// asked for, and <see cref="ContactLimits.NoNumber"/> is the owner's answer that there is none (ADR-270).
    /// </remarks>
    public sealed record Found(string? Email, string? Locale, string? Number = null) : ContactLookup
    {
        public override string ToString() => nameof(Found);
    }

    /// <summary>No such user, a disabled one, or one with no contact, collapsed by the adapter (ADR-052).</summary>
    public sealed record NoSuchCustomer : ContactLookup;
}
