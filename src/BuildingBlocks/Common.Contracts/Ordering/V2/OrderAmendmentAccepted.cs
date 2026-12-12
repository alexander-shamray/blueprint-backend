namespace Common.Contracts.Ordering.V2;

/// <summary>The customer accepted an <see cref="OrderAmendmentProposed"/> (ADR-335).</summary>
/// <remarks>The <see cref="OrderAmended"/> published beside it carries the lines and the revision.</remarks>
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
}
