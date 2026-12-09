namespace Common.Contracts.Catalog.V1;

/// <summary>Both members as they now stand, not as a difference, so a repeat changes nothing (ADR-283).</summary>
public sealed record ProductIdentifiersChanged : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid ProductId { get; init; }

    /// <summary>What an external system calls the product; null for one that is not bound.</summary>
    public required string? ExternalId { get; init; }

    public required IReadOnlyList<string> Barcodes { get; init; }
}
