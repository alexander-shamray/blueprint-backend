namespace Payments.Application.Admin.GetPayment;

/// <summary>What Payments holds for one order, without the payer: an operator needs the money's state.</summary>
public sealed record PaymentView(Guid OrderId, OrderView Order, IntentView? Intent, RefundView? Refund);

/// <summary>Both nullable, since either event can arrive first (§9.4).</summary>
public sealed record OrderView(DateTimeOffset? PlacedAt, DateTimeOffset? CancelledAt);

/// <summary>The action's kind and expiry, never its value, which is the payer's to use (ADR-235).</summary>
/// <param name="PaidAfterCancellationAt">When money was reported for it after its order's cancellation.</param>
/// <param name="ReturnedAt">When that money was recorded as back; null while owed or refused (ADR-255).</param>
/// <param name="CapturedAmount">What was taken of <paramref name="Amount"/>; null until captured (ADR-257).</param>
/// <param name="CaptureFailedAt">When a capture was refused for good, with its reason beside it (ADR-257).</param>
public sealed record IntentView(
    string Status,
    string? Reference,
    decimal Amount,
    string Currency,
    string? DeclineReason,
    DateTimeOffset CreatedAt,
    string? ActionKind,
    DateTimeOffset? ActionExpiresAt,
    DateTimeOffset? PaidAfterCancellationAt = null,
    DateTimeOffset? ReturnedAt = null,
    decimal? CapturedAmount = null,
    DateTimeOffset? CapturedAt = null,
    DateTimeOffset? CaptureFailedAt = null,
    string? CaptureFailureReason = null);

public sealed record RefundView(string Reference, DateTimeOffset VoidedAt);
