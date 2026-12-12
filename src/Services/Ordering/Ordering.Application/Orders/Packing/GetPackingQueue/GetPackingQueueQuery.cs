using Common.Application;

namespace Ordering.Application.Orders.Packing.GetPackingQueue;

/// <summary>The confirmed orders nobody has packed yet, oldest first (ADR-330).</summary>
public sealed record GetPackingQueueQuery(string? Cursor, int Limit) : IQuery<CursorPage<PackingQueueOrder>>;

/// <summary>One order of the queue, nothing of the customer's in it (E.6.16).</summary>
/// <param name="LineCount">How many lines it has, one lowered to zero included.</param>
/// <param name="ClaimedBy"><c>caller</c>, <c>another</c>, or null for an order nobody holds.</param>
/// <param name="ClaimLapsesAt">When that claim lapses unless it is taken again or the order amended.</param>
/// <param name="ProposalOpen">Whether it waits for its customer's answer (ADR-335).</param>
public sealed record PackingQueueOrder(
    Guid OrderId,
    DateTimeOffset PlacedAt,
    int LineCount,
    string? ClaimedBy,
    DateTimeOffset? ClaimLapsesAt,
    bool ProposalOpen);
