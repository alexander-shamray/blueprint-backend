namespace Web.Bff.Persistence;

/// <summary>One amendment put to an order's customer, filled by whichever of its events arrives (ADR-335).</summary>
/// <remarks>The proposal writes every column but <see cref="ClosedAt"/>, which its end writes alone; so an end that
/// arrives first keeps a proposal from ever reading as open.</remarks>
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

    public DateTimeOffset? ClosedAt { get; private set; }
}
