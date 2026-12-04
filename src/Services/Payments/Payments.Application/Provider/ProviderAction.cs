namespace Payments.Application.Provider;

/// <summary>What the customer must do before a payment has a verdict (ADR-233).</summary>
/// <remarks>The payload is a bearer's: a URL to open, or what a client renders as a code (ADR-233).</remarks>
public sealed record ProviderAction(string Kind, string Payload)
{
    public const string Redirect = "redirect";
    public const string Display = "display";
}
