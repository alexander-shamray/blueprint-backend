namespace Common.Contracts.Ordering.V2;

/// <summary>An unpaid order was priced again, for another attempt at its first payment.</summary>
/// <remarks>Every line and amount is the new one. No customer identity, address or free-text personal data (ADR-035,
/// §11.7).</remarks>
public sealed record OrderRepriced : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    /// <summary>The attempt these amounts are for, two or more; a consumer ignores one it has passed.</summary>
    public required int Attempt { get; init; }

    public required decimal TotalAmount { get; init; }

    /// <summary>As <see cref="OrderPlaced.AuthorisationAmount"/>.</summary>
    public required decimal AuthorisationAmount { get; init; }

    public required decimal SubtotalAmount { get; init; }

    public required decimal DiscountAmount { get; init; }

    public required decimal ChargesAmount { get; init; }

    public required decimal TaxAmount { get; init; }

    public required string Currency { get; init; }

    /// <summary>When the new prices stop being held.</summary>
    public required DateTimeOffset PriceHeldUntil { get; init; }

    public required IReadOnlyList<RepricedLine> Lines { get; init; }

    /// <summary>The <see cref="OrderPriceProposed"/> its customer accepted; absent where nobody was asked.</summary>
    public Guid? ProposalId { get; init; }

    /// <summary>What the order came to before; absent where the publisher did not say.</summary>
    public decimal? PreviousTotalAmount { get; init; }
}

/// <summary>A line of the order by its id, with what it now costs.</summary>
public sealed record RepricedLine(
    Guid LineId,
    Guid ProductId,
    decimal UnitPrice,
    decimal DiscountAmount,
    decimal TaxAmount);
