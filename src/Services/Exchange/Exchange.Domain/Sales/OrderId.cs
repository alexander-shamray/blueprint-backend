namespace Exchange.Domain.Sales;

public readonly record struct OrderId(Guid Value)
{
    public override string ToString() => Value.ToString();
}
