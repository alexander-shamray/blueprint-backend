namespace Payments.Application.Provider;

/// <summary>The provider's answer to a <see cref="StartRequest"/>.</summary>
public abstract record StartResult
{
    private StartResult() { }

    public sealed record Authorised(string Reference) : StartResult;

    /// <summary>A provider that charges in one step: the money has moved.</summary>
    public sealed record Captured(string Reference) : StartResult;

    public sealed record Declined(string Reason) : StartResult;

    /// <summary>Nothing is held: the order goes ahead and its money is collected on delivery (ADR-270).</summary>
    public sealed record OnDelivery(string Reference) : StartResult;

    /// <summary>No verdict until the customer acts, and none after <paramref name="ExpiresAt"/>.</summary>
    public sealed record ActionRequired(string Reference, ProviderAction Action, DateTimeOffset ExpiresAt)
        : StartResult;
}
