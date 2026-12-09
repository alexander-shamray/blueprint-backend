using Common.Contracts.Inventory.V1;
using static Platform.IntegrationTests.Contracts.SampleValues;
using V2 = Common.Contracts.Inventory.V2;

namespace Platform.IntegrationTests.Contracts.Inventory;

/// <summary>Inventory's samples, and the stock commands it accepts (ADR-028).</summary>
internal sealed class InventoryContracts : ContractContext
{
    public override string Service => "Inventory";

    public override IReadOnlyDictionary<Type, Func<object>> Samples { get; } = new Dictionary<Type, Func<object>>
    {
        [typeof(StockReserved)] = () => new StockReserved
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order
        },
        [typeof(StockReservationFailed)] = () => new StockReservationFailed
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            UnavailableProductIds = [Product]
        },
        [typeof(StockReleased)] = () => new StockReleased
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order
        },
        [typeof(StockLevelChanged)] = () => new StockLevelChanged
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            ProductId = Product,
            QuantityAvailable = 17
        },
        [typeof(ReserveStock)] = () => new ReserveStock(Order, [new StockLine(Product, 2)]),
        [typeof(ReleaseStock)] = () => new ReleaseStock(Order),
        [typeof(StockLine)] = () => new StockLine(Product, 2),
        [typeof(V2.StockLevelChanged)] = () => new V2.StockLevelChanged
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            ProductId = Product,
            QuantityAvailable = 17.125m
        },
        [typeof(V2.ReserveStock)] = () => new V2.ReserveStock(Order, [new V2.StockLine(Product, 1.25m)]),
        [typeof(V2.StockLine)] = () => new V2.StockLine(Product, 1.25m)
    };

    public override Type[] CommandRoots => [typeof(ReserveStock), typeof(ReleaseStock), typeof(V2.ReserveStock)];

    public override Type[] JudgedPayloads => [typeof(StockLine), typeof(V2.StockLine)];   // ReserveStock reaches it

    public override (Type Contract, string Member)[] ApprovedCommandMembers =>
    [
        (typeof(ReserveStock), "OrderId"),
        (typeof(ReserveStock), "Lines"),
        (typeof(ReleaseStock), "OrderId"),
        (typeof(StockLine), "ProductId"),
        (typeof(StockLine), "Quantity"),
        (typeof(V2.ReserveStock), "OrderId"),
        (typeof(V2.ReserveStock), "Lines"),
        (typeof(V2.StockLine), "ProductId"),
        (typeof(V2.StockLine), "Quantity")
    ];
}
