// Removed with: Ordering
namespace Web.Bff.Persistence;

/// <summary>One new price put to an order's customer, filled by whichever of its events arrives (ADR-416).</summary>
/// <remarks>As <see cref="OrderProposalRow"/>: an end that arrives first keeps it from ever reading as open.</remarks>
public sealed class OrderPriceProposalRow
{
    public Guid OrderId { get; private set; }

    public Guid ProposalId { get; private set; }

    /// <summary>The attempt an acceptance starts, so the order's re-pricing for it ends the proposal too.</summary>
    public int? Attempt { get; private set; }

    public string? Currency { get; private set; }

    public decimal? HeldTotalAmount { get; private set; }

    public decimal? TotalAmount { get; private set; }

    public decimal? HeldAuthorisationAmount { get; private set; }

    public decimal? AuthorisationAmount { get; private set; }

    /// <summary>The lines whose price would change, as a JSON array.</summary>
    public string? Lines { get; private set; }

    public DateTimeOffset? ProposedAt { get; private set; }

    public DateTimeOffset? ExpiresAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>How it ended, as Ordering's open code; null while it has not, or where the code cannot be stored.
    /// </summary>
    public string? Outcome { get; private set; }
}
