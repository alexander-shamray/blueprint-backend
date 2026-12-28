using Common.Domain;
using Ordering.Domain.Common;

namespace Ordering.Domain.Orders;

/// <summary>An amendment put to the customer, and what became of it: the record of their consent (ADR-335).</summary>
/// <remarks>No subject beside <see cref="AcceptedAt"/>: only the order's own customer may answer (ADR-335).</remarks>
public sealed class AmendmentProposal : Entity<ProposalId>
{
    public ProposalState State { get; private set; }

    /// <summary>The lines it would move or add, and no other.</summary>
    public IReadOnlyList<ProposedLine> Lines { get; private set; } = [];

    /// <summary>What the order would come to, in its currency.</summary>
    public decimal Total { get; private set; }

    public DateTimeOffset ProposedAt { get; private set; }

    /// <summary>From this instant it cannot be accepted, whether or not its timer has closed it.</summary>
    public DateTimeOffset ExpiresAt { get; private set; }

    /// <summary>When its customer agreed; null too on one accepted before the column, whose end it was.</summary>
    public DateTimeOffset? AcceptedAt { get; private set; }

    /// <summary>What <see cref="Total"/> was above the amount held, or null where that covered it (ADR-379).</summary>
    public decimal? SupplementAmount { get; private set; }

    /// <summary>The number of the payment it asked for within its order, one or more (ADR-372).</summary>
    public int? SupplementSequence { get; private set; }

    /// <summary>How long the payment is waited for, counted from the acceptance.</summary>
    public DateTimeOffset? PaymentExpiresAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    // EF Core materialisation only (§5.4).
    private AmendmentProposal() { }

    /// <summary>Internal: only <see cref="Order.Propose"/> opens one, its lines already judged.</summary>
    internal AmendmentProposal(
        ProposalId id,
        IReadOnlyList<ProposedLine> lines,
        decimal total,
        DateTimeOffset proposedAt,
        DateTimeOffset expiresAt)
    {
        Id = id;
        Lines = lines;
        Total = total;
        ProposedAt = proposedAt;
        ExpiresAt = expiresAt;
    }

    /// <summary>Its lines as they are taken from now, the products and quantities the same (ADR-381).</summary>
    internal void Relocate(IReadOnlyList<ProposedLine> lines) => Lines = lines;

    internal void Accept(DateTimeOffset now)
    {
        AcceptedAt = now;
        Close(ProposalState.Accepted, now);
    }

    internal void AwaitPayment(decimal supplement, int sequence, DateTimeOffset now, DateTimeOffset expiresAt)
    {
        State = ProposalState.AwaitingPayment;
        AcceptedAt = now;
        SupplementAmount = supplement;
        SupplementSequence = sequence;
        PaymentExpiresAt = expiresAt;
    }

    internal void Close(ProposalState state, DateTimeOffset now)
    {
        State = state;
        ClosedAt = now;
    }
}

/// <summary>A line as an amendment leaves it: one the order has, or a new one under the id it will take.</summary>
/// <param name="UnitPrice">In the order's currency, fixed when the amendment was made (ADR-334).</param>
/// <param name="Tax">Fixed with the price; null for <see cref="TaxRate.None"/>.</param>
/// <param name="Location">As the line keeps it, or would (ADR-358).</param>
/// <param name="MovesTo">Where a line the order has is filled from instead, or null where it stays (ADR-381).</param>
public sealed record ProposedLine(
    OrderLineId LineId,
    ProductId ProductId,
    string Unit,
    decimal Quantity,
    decimal UnitPrice,
    OrderLineId? Replaces = null,
    string? ProductName = null,
    TaxRate? Tax = null,
    LocationId? Location = null,
    LocationId? MovesTo = null);
