using Common.Domain;

namespace Payments.Domain.Intents;

/// <summary>What the customer does to pay at the provider, kept while the intent is pending.</summary>
/// <remarks>The value is a bearer's, so it is left out of what the record prints (ADR-235).</remarks>
public sealed record PaymentAction
{
    /// <summary>An address the client opens.</summary>
    public const string Redirect = "redirect";

    /// <summary>An opaque payload the client renders as a code.</summary>
    public const string Display = "display";

    public const int MaxKindLength = 16;
    public const int MaxValueLength = 2048;

    public PaymentAction(string kind, string value, DateTimeOffset expiresAt)
    {
        if (kind is not (Redirect or Display))
            throw new DomainException("A payment action is a redirect or a display.");

        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxValueLength)
            throw new DomainException($"A payment action's value is 1 to {MaxValueLength} characters.");

        Kind = kind;
        Value = value;
        ExpiresAt = expiresAt;
    }

    public string Kind { get; }
    public string Value { get; }
    public DateTimeOffset ExpiresAt { get; }

    public override string ToString() => $"{nameof(PaymentAction)} {{ Kind = {Kind}, ExpiresAt = {ExpiresAt:O} }}";
}
