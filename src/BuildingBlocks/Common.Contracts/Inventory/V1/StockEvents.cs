namespace Common.Contracts.Inventory.V1;

/// <summary>The saga's cue to authorise payment (§9.6).</summary>
public sealed record StockReserved : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    /// <summary>Each line where it is held; absent on one published before lines were carried (ADR-328).</summary>
    public IReadOnlyList<ReservedLine>? Lines { get; init; }
}

/// <summary>A held line: the product, its quantity as a decimal (ADR-282) and the location holding it.</summary>
public sealed record ReservedLine(Guid ProductId, decimal Quantity, Guid LocationId);

/// <summary>Carries the failed ids, because the saga finalises on it before anyone can ask (§9.6).</summary>
public sealed record StockReservationFailed : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    public required IReadOnlyList<Guid> UnavailableProductIds { get; init; }
}

/// <summary>Lines of an amended order that are not held where the order says (ADR-381).</summary>
public sealed record StockMoveFailed : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    /// <summary>The order's revision that asked, as <c>OrderAmended</c> numbered it.</summary>
    public required int Revision { get; init; }

    public required IReadOnlyList<UnmovedLine> Lines { get; init; }
}

/// <summary>A product the order says is at one location and Inventory still holds at another.</summary>
public sealed record UnmovedLine(Guid ProductId, Guid RequestedLocationId, Guid LocationId);

/// <summary>A postcondition, so it may arrive unasked and carries no quantity (ADR-024).</summary>
public sealed record StockReleased : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }
}
