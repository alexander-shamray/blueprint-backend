using Payments.Domain.Refunds;

namespace Payments.Application.Admin.GetPayment;

/// <summary>What Payments holds for one order, without the payer: an operator needs the money's state.</summary>
/// <param name="Refunds">The order's void and every refund of it, oldest first; empty where there is none.</param>
/// <param name="Supplements">The payments beside the first, in sequence; empty where there is none (ADR-372).</param>
public sealed record PaymentView(
    Guid OrderId,
    OrderView Order,
    IntentView? Intent,
    IReadOnlyList<RefundView> Refunds,
    IReadOnlyList<IntentView> Supplements);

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
    string? CaptureFailureReason = null,
    int Sequence = 0);

/// <summary>One row of money back (ADR-258): a void of a hold, or a refund under its own id.</summary>
/// <param name="Kind"><c>Void</c> or <c>Refund</c>; a void returned no money that was taken.</param>
/// <param name="Status"><c>Accepted</c> while only taken, then <c>Succeeded</c> or <c>Failed</c>.</param>
/// <param name="SettledAt">When it succeeded or failed; null while accepted.</param>
/// <param name="Sequence">The payment it returns, as <see cref="IntentView.Sequence"/> numbers them.</param>
public sealed record RefundView(
    Guid RefundId,
    string Kind,
    string Status,
    decimal Amount,
    string Currency,
    string Reason,
    string Reference,
    DateTimeOffset RequestedAt,
    DateTimeOffset? SettledAt,
    string? FailureReason,
    int Sequence = 0)
{
    /// <summary>The order's lines it was asked for; null where it is by amount (ADR-361).</summary>
    public IReadOnlyList<RefundLine>? Lines { get; init; }
}
