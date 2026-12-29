namespace Common.Contracts.Ordering.V2;

/// <summary>Sent by a picking service, on Ordering's picking queue, where nothing of the order was found (ADR-394).
/// </summary>
/// <remarks>It names no reason, since it has one, <c>CancelReasons.OutOfStock</c> (ADR-394). A command carries no
/// envelope and is deduplicated on the transport's id (§9.1, §9.5).</remarks>
public sealed record CancelUnfilledOrder(Guid OrderId)
{
    /// <summary>The highest <see cref="OrderAmended.Revision"/> the sender has followed, zero for none; an order at any
    /// other is not ended. Absent asks for no such check (ADR-433).</summary>
    public int? Revision { get; init; }
}
