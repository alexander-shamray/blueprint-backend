namespace Common.Contracts.Inventory.V2;

/// <summary>Version 1's level as a decimal (ADR-281): not a delta, so a redelivery never double-counts (§6.6).</summary>
public sealed record StockLevelChanged : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid ProductId { get; init; }

    public required decimal QuantityAvailable { get; init; }
}
