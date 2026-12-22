namespace Payments.Domain.Refunds;

/// <summary>A line of the order a refund is for, in its sender's words: kept and passed on (ADR-361).</summary>
public sealed record RefundLine(Guid LineId, decimal Quantity, decimal Amount);
