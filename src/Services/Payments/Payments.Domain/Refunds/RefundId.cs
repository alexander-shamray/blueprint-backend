namespace Payments.Domain.Refunds;

/// <summary>§5.2's typed identifier for one refund: the id its provider is sent, and so its key there (ADR-258).</summary>
public readonly record struct RefundId(Guid Value)
{
    public static RefundId New() => new(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}
