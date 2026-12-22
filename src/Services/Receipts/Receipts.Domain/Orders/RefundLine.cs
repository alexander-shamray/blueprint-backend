namespace Receipts.Domain.Orders;

/// <summary>A line of the order a refund is for, in its sender's words (ADR-361).</summary>
public sealed record RefundLine(Guid LineId, decimal Quantity, decimal Amount);

/// <summary>What a refund gives back of a line that was packed.</summary>
public sealed record ReturnedLine(PackedLine Line, decimal Quantity, decimal Amount);
