// Removed with: Ordering
namespace Web.Bff.Persistence;

/// <summary>One amendment put to an order's customer, filled by whichever of its events arrives (ADR-335).</summary>
/// <remarks>Each event writes columns of its own, so an end that arrives first keeps a proposal from ever reading as
/// open. One that was paid for ends by <see cref="OrderRow.AppliedSupplement"/> instead (ADR-379).</remarks>
public sealed class OrderProposalRow
{
    public Guid OrderId { get; private set; }

    public Guid ProposalId { get; private set; }

    public string? Currency { get; private set; }

    public decimal? TotalAmount { get; private set; }

    /// <summary>The lines the proposal would change, as a JSON array.</summary>
    public string? Lines { get; private set; }

    public DateTimeOffset? ProposedAt { get; private set; }

    public DateTimeOffset? ExpiresAt { get; private set; }

    /// <summary>What its acceptance asked the buyer to pay, null where it asked for nothing (ADR-379).</summary>
    public decimal? SupplementAmount { get; private set; }

    /// <summary>Which of the order's payments that is, as Payments' action read takes it (ADR-372).</summary>
    public int? SupplementSequence { get; private set; }

    public DateTimeOffset? PaymentExpiresAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }
}
