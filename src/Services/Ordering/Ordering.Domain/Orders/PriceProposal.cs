using Common.Domain;

namespace Ordering.Domain.Orders;

/// <summary>A changed price put to the customer of an unpaid order, and what became of it.</summary>
/// <remarks>It keeps no subject, as <see cref="AmendmentProposal"/> keeps none: only the customer may answer.</remarks>
public sealed class PriceProposal : Entity<ProposalId>
{
    /// <summary>The payment attempt an acceptance starts.</summary>
    public int Attempt { get; private set; }

    /// <summary>Never <see cref="ProposalState.AwaitingPayment"/> nor what follows it, which are an amendment's.
    /// </summary>
    public ProposalState State { get; private set; }

    /// <summary>The lines whose price it changes, and no other.</summary>
    public IReadOnlyList<ProposedLinePrice> Lines { get; private set; } = [];

    /// <summary>What the order would come to, in its currency.</summary>
    public decimal Total { get; private set; }

    /// <summary>What would be held for it.</summary>
    public decimal AuthorisationAmount { get; private set; }

    public DateTimeOffset ProposedAt { get; private set; }

    /// <summary>From this instant it cannot be answered, whether or not the wait for it was ended.</summary>
    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    // EF Core materialisation only (§5.4).
    private PriceProposal() { }

    /// <summary>Internal: only <see cref="Order.Reprice"/> opens one.</summary>
    internal PriceProposal(int attempt, PriceComparison comparison, DateTimeOffset now, DateTimeOffset expiresAt)
    {
        Id = new ProposalId(Guid.CreateVersion7());
        Attempt = attempt;
        Lines = [.. comparison.Changed.Select(c => new ProposedLinePrice(c.Line, c.Held, c.Current))];
        Total = comparison.Total.Amount;
        AuthorisationAmount = comparison.AuthorisationAmount.Amount;
        ProposedAt = now;
        ExpiresAt = expiresAt;
    }

    internal void Close(ProposalState state, DateTimeOffset now)
    {
        State = state;
        ClosedAt = now;
    }
}

/// <summary>What one unit of a line was held at and what it would cost, in the order's currency.</summary>
public sealed record ProposedLinePrice(OrderLineId LineId, decimal HeldUnitPrice, decimal UnitPrice);
