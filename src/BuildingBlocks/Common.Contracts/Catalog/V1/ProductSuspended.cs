namespace Common.Contracts.Catalog.V1;

/// <summary>A published product went off sale, raised once per change of the combined answer (ADR-291).</summary>
/// <remarks>Which side suspended it is not carried: a consumer needs only the combined answer (ADR-291).</remarks>
public sealed record ProductSuspended : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid ProductId { get; init; }
}
