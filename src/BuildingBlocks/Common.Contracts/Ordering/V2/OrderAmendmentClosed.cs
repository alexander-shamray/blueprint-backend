namespace Common.Contracts.Ordering.V2;

/// <summary>An <see cref="OrderAmendmentProposed"/> ended without being accepted, the order as it was (ADR-335).
/// </summary>
public sealed record OrderAmendmentClosed : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    public required Guid ProposalId { get; init; }

    /// <summary>Why: <c>declined</c>, <c>expired</c>, <c>withdrawn</c> or <c>cancelled</c>, a set that may grow.
    /// </summary>
    public required string Outcome { get; init; }
}
