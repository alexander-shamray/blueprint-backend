namespace Payments.Application.Provider;

/// <summary>The provider's current view of one payment, for reconciliation.</summary>
public sealed record ProviderPayment(
    string Reference,
    string Status,
    decimal AuthorisedAmount,
    decimal CapturedAmount,
    string Currency,
    IReadOnlyList<ProviderRefund> Refunds)
{
    public const string Pending = "pending";
    public const string Authorised = "authorised";
    public const string Captured = "captured";
    public const string Declined = "declined";
    public const string Voided = "voided";
}
