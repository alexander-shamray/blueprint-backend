namespace Payments.Application.Provider;

/// <summary>What the customer must do before a payment has a verdict (ADR-234).</summary>
/// <remarks>The payload is a bearer's: a URL to open, or what a client renders as a code (ADR-234).</remarks>
public sealed record ProviderAction(string Kind, string Payload)
{
    public const string Redirect = "redirect";
    public const string Display = "display";

    // Left out of what the record prints, and so of whatever prints a record that holds one (ADR-235).
    public override string ToString() => $"{nameof(ProviderAction)} {{ Kind = {Kind} }}";
}
