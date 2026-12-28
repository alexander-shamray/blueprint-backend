namespace Common.Contracts.Ordering.V2;

/// <summary>A changed price was put to the customer of an unpaid order; the order has not changed.</summary>
/// <remarks>An order has at most one open, which an <see cref="OrderPriceProposalClosed"/> ends. No customer identity,
/// address or free-text personal data (ADR-035, §11.7).</remarks>
public sealed record OrderPriceProposed : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    /// <summary>Unique within its order.</summary>
    public required Guid ProposalId { get; init; }

    /// <summary>The attempt at the order's first payment an acceptance starts, two or more.</summary>
    public required int Attempt { get; init; }

    /// <summary>What the order comes to at the prices it was held at.</summary>
    public required decimal HeldTotalAmount { get; init; }

    /// <summary>What the order would come to.</summary>
    public required decimal TotalAmount { get; init; }

    /// <summary>As <see cref="OrderPlaced.AuthorisationAmount"/>, at the prices the order was held at.</summary>
    public required decimal HeldAuthorisationAmount { get; init; }

    /// <summary>As <see cref="OrderPlaced.AuthorisationAmount"/>, at the prices proposed.</summary>
    public required decimal AuthorisationAmount { get; init; }

    public required string Currency { get; init; }

    /// <summary>When the customer can no longer accept it.</summary>
    public required DateTimeOffset ExpiresAt { get; init; }

    /// <summary>The lines whose price changed, and no other.</summary>
    public required IReadOnlyList<ProposedPrice> Lines { get; init; }
}

/// <summary>A line of the order by its id, with the price of one unit as it was held and as it would be.</summary>
public sealed record ProposedPrice(Guid LineId, Guid ProductId, decimal HeldUnitPrice, decimal UnitPrice);
