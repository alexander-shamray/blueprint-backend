namespace Notifications.Application.Contacts;

/// <summary>The owner's answer about one customer (ADR-052).</summary>
public abstract record ContactLookup
{
    private ContactLookup()
    {
    }

    /// <summary>A proved mailbox or number or both, and a language tag where held; its text names none (§13.4).</summary>
    /// <remarks>
    /// A null <c>Email</c> is a customer with no proved mailbox, found by a proved number alone (ADR-313). A null
    /// <c>Number</c> was not asked for, as a deployment with no SMS provider never reads one;
    /// <see cref="ContactLimits.NoNumber"/> is the owner's answer that there is none (ADR-270).
    /// </remarks>
    public sealed record Found(string? Email, string? Locale, string? Number = null) : ContactLookup
    {
        public override string ToString() => nameof(Found);
    }

    /// <summary>No such user, a disabled one, or one with neither contact, collapsed at the adapter (ADR-052).</summary>
    public sealed record NoSuchCustomer : ContactLookup;
}
