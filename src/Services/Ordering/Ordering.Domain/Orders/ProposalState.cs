namespace Ordering.Domain.Orders;

/// <summary>Where a proposal stands; every state but <see cref="Open"/> is final (ADR-335).</summary>
public enum ProposalState
{
    Open,
    Accepted,
    Declined,
    Expired,
    Withdrawn,
    Cancelled
}
