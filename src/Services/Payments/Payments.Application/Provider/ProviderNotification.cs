namespace Payments.Application.Provider;

/// <summary>What a provider reported, once the channel has authenticated it.</summary>
/// <remarks>ADR-241: <paramref name="Reason"/> is a decline's code, and absent from every other kind.</remarks>
public sealed record ProviderNotification(
    string EventId,
    string Reference,
    string Kind,
    decimal Amount,
    string Currency,
    DateTimeOffset OccurredAt,
    Guid? RefundId,
    string? Reason = null)
{
    public const string Authorised = "authorised";
    public const string Captured = "captured";
    public const string Declined = "declined";
    public const string RefundSucceeded = "refund_succeeded";
    public const string RefundFailed = "refund_failed";
}
