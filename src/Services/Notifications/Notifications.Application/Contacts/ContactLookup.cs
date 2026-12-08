namespace Notifications.Application.Contacts;

/// <summary>The owner's answer about one customer (ADR-052).</summary>
public abstract record ContactLookup
{
    private ContactLookup()
    {
    }

    /// <summary>A mailbox, and a language tag and number where held; its text names none (§13.4).</summary>
    /// <remarks>
    /// A null <c>Number</c> was not asked for, as a deployment with no SMS provider never reads one;
    /// <see cref="ContactLimits.NoNumber"/> is the owner's answer that there is none (ADR-269).
    /// </remarks>
    public sealed record Found(string Email, string? Locale, string? Number = null) : ContactLookup
    {
        public override string ToString() => nameof(Found);
    }

    /// <summary>No such user, a disabled one, or one with no mailbox, collapsed at the adapter (ADR-052).</summary>
    public sealed record NoSuchCustomer : ContactLookup;
}
