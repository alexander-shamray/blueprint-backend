namespace Common.Contracts.Ordering.V2;

/// <summary>An unpaid order's held prices are no longer the current ones; the order has not changed.</summary>
public sealed record OrderPricesMoved : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    /// <summary>The attempt at the order's first payment that has to end before the order is priced again.</summary>
    public required int Attempt { get; init; }
}
