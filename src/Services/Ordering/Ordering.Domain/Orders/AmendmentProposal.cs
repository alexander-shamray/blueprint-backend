using Common.Domain;
using Ordering.Domain.Common;

namespace Ordering.Domain.Orders;

/// <summary>An amendment put to the customer, and what became of it: the record of their consent (ADR-335).</summary>
/// <remarks>No subject beside <see cref="ClosedAt"/>: only the order's own customer may answer (ADR-335).</remarks>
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

    internal void Close(ProposalState state, DateTimeOffset now)
    {
        State = state;
        ClosedAt = now;
    }
}

/// <summary>A line as an amendment leaves it: one the order has, or a new one under the id it will take.</summary>
/// <param name="UnitPrice">In the order's currency, fixed when the amendment was made (ADR-334).</param>
/// <param name="ProductName">As the line keeps it, or would.</param>
/// <param name="Tax">Fixed with the price; null for <see cref="TaxRate.None"/>.</param>
/// <param name="Location">As the line keeps it, or would (ADR-358).</param>
public sealed record ProposedLine(
    OrderLineId LineId,
    ProductId ProductId,
    string Unit,
    decimal Quantity,
    decimal UnitPrice,
    OrderLineId? Replaces = null,
    string? ProductName = null,
    TaxRate? Tax = null,
    LocationId? Location = null);
