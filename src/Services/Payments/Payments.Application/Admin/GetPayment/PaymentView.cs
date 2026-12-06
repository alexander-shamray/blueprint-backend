namespace Payments.Application.Admin.GetPayment;

/// <summary>What Payments holds for one order, without the payer: an operator needs the money's state.</summary>
public sealed record PaymentView(Guid OrderId, OrderView Order, IntentView? Intent, RefundView? Refund);

/// <summary>Both nullable, since either event can arrive first (§9.4).</summary>
public sealed record OrderView(DateTimeOffset? PlacedAt, DateTimeOffset? CancelledAt);

/// <summary>The action's kind and expiry, never its value, which is the payer's to use (ADR-235).</summary>
/// <param name="PaidAfterCancellationAt">When money was reported for the payment after its order's cancellation.</param>
/// <param name="ReturnedAt">When that money was recorded as returned; null while it is owed or was refused (ADR-255).</param>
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
    DateTimeOffset? ReturnedAt = null);

public sealed record RefundView(string Reference, DateTimeOffset VoidedAt);
