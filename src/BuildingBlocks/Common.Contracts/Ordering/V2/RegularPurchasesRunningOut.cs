namespace Common.Contracts.Ordering.V2;

/// <summary>Something a customer buys regularly is newly running out.</summary>
/// <remarks>It names no product, so no reader of it learns what a person buys. It is for whoever reminds them, who
/// asks first whether they agreed to be (ADR-364).</remarks>
public sealed record RegularPurchasesRunningOut : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid ReminderId { get; init; }

    public required Guid CustomerId { get; init; }

    /// <summary>The requests the customer was already erased under when it was raised (ADR-099).</summary>
    public required IReadOnlyList<Guid> ErasedUnder { get; init; }
}
