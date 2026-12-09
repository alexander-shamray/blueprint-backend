namespace Common.Contracts.Catalog.V1;

/// <summary>A suspended product is for sale again, both of its suspensions lifted (ADR-291).</summary>
public sealed record ProductResumed : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid ProductId { get; init; }
}
