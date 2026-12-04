namespace Payments.Application.Provider;

/// <summary>What a provider reported, once the channel has authenticated it.</summary>
public sealed record ProviderNotification(
    string EventId,
    string Reference,
    string Kind,
    decimal Amount,
    string Currency,
    DateTimeOffset OccurredAt,
    Guid? RefundId)
{
    public const string Authorised = "authorised";
    public const string Captured = "captured";
    public const string Declined = "declined";
    public const string RefundSucceeded = "refund_succeeded";
    public const string RefundFailed = "refund_failed";
}
