// Removed with: Ordering
namespace Web.Bff.Persistence;

/// <summary>One order as the projection knows it: a column per fact E.6.10 returns, or one it writes them by.</summary>
/// <remarks>
/// Written and read through SQL, never through this type, which exists to define the table (§7.2). Every column
/// but the key and the two BFF instants is nullable, because any of the order's events can create it.
/// </remarks>
public sealed class OrderRow
{
    public Guid OrderId { get; private set; }

    public Guid? CustomerId { get; private set; }

    public string? Currency { get; private set; }

    public decimal? TotalAmount { get; private set; }

    /// <summary>What the total is made of, as JSON, written with it; null where its event did not say (ADR-341).
    /// </summary>
    public string? Breakdown { get; private set; }

    /// <summary>The most the buyer was told they may be charged, which no amendment moves (ADR-315).</summary>
    public decimal? AuthorisationAmount { get; private set; }

    /// <summary>Until when an unpaid order keeps its prices, the latest it was told; null without a hold.</summary>
    public DateTimeOffset? PriceHeldUntil { get; private set; }

    /// <summary>The payment attempt the order's prices are for, which only a higher one's re-pricing moves (ADR-416).
    /// </summary>
    public int PricedAttempt { get; private set; }

    /// <summary>The last re-pricing's amounts and line prices, as JSON; null while the placement's stand.</summary>
    /// <remarks>Kept because it may arrive before the lines it prices and the charges it leaves as they were (ADR-416).
    /// </remarks>
    public string? Repricing { get; private set; }

    /// <summary>The last amendment the total and the lines were taken at; null until one arrives (ADR-324).</summary>
    public int? Revision { get; private set; }

    /// <summary>The last supplement an amendment was applied on; null until one is (ADR-379).</summary>
    /// <remarks>Ordering numbers them in turn (ADR-372), so a proposal waiting for this one or an earlier has ended.
    /// </remarks>
    public int? AppliedSupplement { get; private set; }

    public DateTimeOffset? PlacedAt { get; private set; }

    public DateTimeOffset? ConfirmedAt { get; private set; }

    /// <summary>When the order's content became final, which is no status of its own (ADR-329).</summary>
    public DateTimeOffset? PackedAt { get; private set; }

    public DateTimeOffset? DispatchedAt { get; private set; }

    public DateTimeOffset? DeliveredAt { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    public string? CancelOutcome { get; private set; }

    public DateTimeOffset? AuthorisedAt { get; private set; }

    public decimal? AuthorisedAmount { get; private set; }

    /// <summary>What Payments took and when, which no response returns yet (ADR-257).</summary>
    public DateTimeOffset? CapturedAt { get; private set; }

    public decimal? CapturedAmount { get; private set; }

    public DateTimeOffset? RefundedAt { get; private set; }

    public decimal? RefundedAmount { get; private set; }

    /// <summary>The payment events' currency, labelling both amounts; one may precede <c>Currency</c>.</summary>
    public string? PaymentCurrency { get; private set; }

    public string? TrackingNumber { get; private set; }

    /// <summary>What a pending payment asks of its customer, and until when; never its value (ADR-248).</summary>
    public string? PaymentActionKind { get; private set; }

    public DateTimeOffset? PaymentActionExpiresAt { get; private set; }

    /// <summary>The attempt that asks for it; null on a row the version before wrote, which knew only the first.
    /// </summary>
    public int? PaymentActionAttempt { get; private set; }

    /// <summary>When the newest of the order's fiscal receipts was issued; null while it has none (ADR-366).</summary>
    public DateTimeOffset? ReceiptIssuedAt { get; private set; }

    /// <summary>The erasure requests the order was placed after, as a JSON array; each keeps it (ADR-099).</summary>
    public string ErasedUnder { get; private set; } = "[]";

    /// <summary>The BFF's clock at insert, which orders the list and never changes.</summary>
    public DateTimeOffset FirstSeenAt { get; private set; }

    /// <summary>The BFF's clock at the row's last write, which both routes return.</summary>
    /// <remarks>ADR-261: a write that only keeps a fact no response returns leaves it.</remarks>
    public DateTimeOffset AsOf { get; private set; }
}
