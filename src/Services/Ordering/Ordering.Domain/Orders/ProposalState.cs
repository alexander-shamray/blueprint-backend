namespace Ordering.Domain.Orders;

/// <summary>Where a proposal stands; open or awaiting its supplement's payment, and otherwise final (ADR-335,
/// ADR-374).</summary>
public enum ProposalState
{
    Open,
    Accepted,
    Declined,
    Expired,
    Withdrawn,
    Cancelled,

    /// <summary>Accepted, and applied once the supplement it needs is paid.</summary>
    AwaitingPayment,

    /// <summary>Accepted, and its supplement was declined or not paid in time.</summary>
    Unpaid
}
