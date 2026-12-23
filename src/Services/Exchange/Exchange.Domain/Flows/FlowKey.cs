namespace Exchange.Domain.Flows;

/// <summary>Names one flow: a kind, and for stock the location, each of which is read by itself.</summary>
public readonly record struct FlowKey(string Value)
{
    /// <summary>Room for a kind, a separator and a location's id.</summary>
    public const int MaxLength = 50;

    public static readonly FlowKey Products = new("products");

    public static readonly FlowKey Prices = new("prices");

    public static FlowKey Stock(Guid locationId) => new($"stock:{locationId:D}");

    public override string ToString() => Value;
}
