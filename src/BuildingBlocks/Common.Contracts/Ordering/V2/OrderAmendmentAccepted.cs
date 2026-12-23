namespace Common.Contracts.Ordering.V2;

/// <summary>The customer accepted an <see cref="OrderAmendmentProposed"/> (ADR-335).</summary>
/// <remarks>The <see cref="OrderAmended"/> that carries the lines and the revision is published beside it, or once
/// its supplement is authorised where it has one (ADR-372).</remarks>
public sealed record OrderAmendmentAccepted : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    public required Guid ProposalId { get; init; }

    /// <summary>What the order comes to now, as the proposal stated it.</summary>
    public required decimal TotalAmount { get; init; }

    public required string Currency { get; init; }

    /// <summary>What the total is above the amount held, to be paid before the amendment is applied; absent where the
    /// amount held covers it (ADR-372).</summary>
    public decimal? SupplementAmount { get; init; }

    /// <summary>The number of that payment within its order, one or more; absent with the amount.</summary>
    public int? SupplementSequence { get; init; }

    /// <summary>When the proposal closes unless that payment is made; absent with the amount (ADR-374).</summary>
    public DateTimeOffset? SupplementExpiresAt { get; init; }
}
