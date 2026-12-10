namespace Common.Contracts.Catalog.V1;

/// <summary>A published product's names as they now stand, whole, so a repeat changes nothing (ADR-304).</summary>
public sealed record ProductRenamed : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid ProductId { get; init; }

    public required string Name { get; init; }

    /// <summary>The name per locale, keyed by tag, as <c>ProductPublished.Names</c>; empty for none.</summary>
    public required IReadOnlyDictionary<string, string> Names { get; init; }
}
