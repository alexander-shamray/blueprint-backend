namespace Common.Contracts.Ordering.V2;

/// <summary>An unpaid order's prices had not changed when their hold ended, so they are held for longer.</summary>
public sealed record OrderPriceHoldExtended : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    /// <summary>The attempt at the order's first payment that goes on, one or more.</summary>
    public required int Attempt { get; init; }

    /// <summary>When the hold ends now; a consumer keeps the latest it was told.</summary>
    public required DateTimeOffset PriceHeldUntil { get; init; }
}
