namespace Common.Contracts.Inventory.V2;

/// <summary>A level as a decimal (ADR-282); not a delta, so a redelivery counts once (§6.6).</summary>
public sealed record StockLevelChanged : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid ProductId { get; init; }

    public required decimal QuantityAvailable { get; init; }

    /// <summary>Where the figure moved; absent on one published before it was carried (ADR-332).</summary>
    public Guid? LocationId { get; init; }

    /// <summary>That location's part of the quantity, nothing while it is disabled.</summary>
    public decimal? LocationAvailable { get; init; }
}
