namespace Common.Contracts.Ordering.V2;

/// <summary>An amendment the customer has to agree to was put to them; the order has not changed (ADR-335).</summary>
/// <remarks>An order has at most one open, which an <see cref="OrderAmendmentAccepted"/> or an
/// <see cref="OrderAmendmentClosed"/> ends. No customer identity, address or free-text personal data (ADR-035,
/// §11.7).</remarks>
public sealed record OrderAmendmentProposed : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    /// <summary>The id of the amendment it was made from, unique within its order.</summary>
    public required Guid ProposalId { get; init; }

    /// <summary>What the order would come to.</summary>
    public required decimal TotalAmount { get; init; }

    public required decimal HeldAmount { get; init; }

    public required string Currency { get; init; }

    /// <summary>When the customer can no longer accept it.</summary>
    public required DateTimeOffset ExpiresAt { get; init; }

    /// <summary>Every line as the order would hold it, those the proposal leaves alone included.</summary>
    public required IReadOnlyList<ProposedLine> Lines { get; init; }
}

/// <summary>A line as proposed: <c>CurrentQuantity</c> is held now, zero on one the proposal would add.</summary>
/// <param name="ReplacesLineId">The line it goes in place of, if any, which is in the same list.</param>
public sealed record ProposedLine(
    Guid LineId,
    Guid ProductId,
    string Unit,
    decimal CurrentQuantity,
    decimal Quantity,
    decimal UnitPrice,
    Guid? ReplacesLineId);
