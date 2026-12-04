namespace Payments.Application.Provider;

/// <summary>One refund as the provider holds it, under the id the caller gave.</summary>
public sealed record ProviderRefund(Guid RefundId, string Status, decimal Amount)
{
    public const string Accepted = "accepted";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
}
