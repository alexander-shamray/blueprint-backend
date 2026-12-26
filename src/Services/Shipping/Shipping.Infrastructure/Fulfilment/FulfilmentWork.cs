using System.Text.Json;

namespace Shipping.Infrastructure.Fulfilment;

/// <summary>One leased row, with the two instants the give-up age is measured from (ADR-054).</summary>
/// <remarks>The trace pair is the write that asked for this pass, restored as its parent (§9.4). <c>TakenBefore</c> is
/// <see cref="Shipping.Domain.Shipments.Shipment.MayHoldUnansweredBooking"/> as it stood before this claim.</remarks>
public sealed record FulfilmentWork(
    Guid Id,
    Guid OrderId,
    string Status,
    string? CarrierReference,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CancellationRequestedAt,
    string? TraceParent,
    string? TraceState,
    DateTimeOffset LockedUntil,
    string ErasedUnder = "[]",
    bool TakenBefore = false)
{
    /// <summary>The requests the order was placed under, read from the column's JSON (ADR-103).</summary>
    public IReadOnlyList<Guid> PlacedAfter => JsonSerializer.Deserialize<List<Guid>>(ErasedUnder) ?? [];
}
