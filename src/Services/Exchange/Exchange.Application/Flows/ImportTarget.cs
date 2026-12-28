using Exchange.Domain.Flows;

namespace Exchange.Application.Flows;

/// <summary>What a flow is read of.</summary>
/// <param name="LocationId">Null for every kind but stock.</param>
public sealed record ImportTarget(FlowKey Flow, FlowKind Kind, Guid? LocationId = null)
{
    public static readonly ImportTarget Products = new(FlowKey.Products, FlowKind.Products);

    public static readonly ImportTarget Prices = new(FlowKey.Prices, FlowKind.Prices);

    /// <summary>The stock of the locations Inventory has never named, which can fail and can be read of nothing.</summary>
    public static readonly ImportTarget UnnamedStock = Stock(Guid.Empty);

    public static ImportTarget Stock(Guid locationId) =>
        new(FlowKey.Stock(locationId), FlowKind.Stock, locationId);
}
