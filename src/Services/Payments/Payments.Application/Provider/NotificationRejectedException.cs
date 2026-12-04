namespace Payments.Application.Provider;

/// <summary>An inbound request the channel does not accept as its provider's.</summary>
/// <remarks>The reason is for a metric and a log; the caller learns only that it was refused (ADR-234).</remarks>
public sealed class NotificationRejectedException(string reason)
    : Exception($"A provider notification was rejected: {reason}.")
{
    public const string Signature = "signature";
    public const string Timestamp = "timestamp";
    public const string Malformed = "malformed";

    public string Reason { get; } = reason;
}
