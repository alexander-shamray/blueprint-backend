namespace Ordering.Domain.Orders;

/// <summary>A proposal's identity within its order: the id of the amendment it was made from (ADR-335).</summary>
/// <remarks>No <c>New()</c>, for <see cref="CustomerId"/>'s reason.</remarks>
public readonly record struct ProposalId(Guid Value)
{
    public override string ToString() => Value.ToString();
}
