namespace Receipts.Domain.Orders;

/// <summary>Money returned, or a hold released, from the payment <see cref="Reference"/> names.</summary>
public sealed class Refund
{
    private readonly List<RefundLine> _lines = [];

    /// <summary>The refund's own id, or the order's where its publisher gave none (ADR-258).</summary>
    public Guid Id { get; private set; }

    public string Reference { get; private set; } = "";
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "";
    public DateTimeOffset RefundedAt { get; private set; }

    /// <summary>The payment channel's name; null from a publisher that stated none (ADR-361).</summary>
    public string? Channel { get; private set; }

    /// <summary>The order's lines it is for, in its sender's words; empty where it is by amount (ADR-361).</summary>
    public IReadOnlyList<RefundLine> Lines => _lines.AsReadOnly();

    /// <summary>Taken off the sale receipt, or given one of its own; until then it is counted in neither.</summary>
    public bool Settled { get; private set; }

    private Refund() { }

    public Refund(
        Guid id,
        string reference,
        decimal amount,
        string currency,
        DateTimeOffset refundedAt,
        string? channel = null,
        IReadOnlyList<RefundLine>? lines = null)
    {
        Id = id;
        Reference = reference;
        Amount = amount;
        Currency = currency;
        RefundedAt = refundedAt;
        Channel = channel;
        _lines.AddRange(lines ?? []);
    }

    internal void Settle() => Settled = true;
}
