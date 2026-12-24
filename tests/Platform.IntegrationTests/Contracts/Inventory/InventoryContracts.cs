using Common.Contracts.Inventory.V1;
using Common.Contracts.Inventory.V2;
using static Platform.IntegrationTests.Contracts.SampleValues;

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
            OrderId = Order,
            Lines = [new ReservedLine(Product, 1.25m, Location)]
        },
        [typeof(ReservedLine)] = () => new ReservedLine(Product, 1.25m, Location),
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
        [typeof(StockMoveFailed)] = () => new StockMoveFailed
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            OrderId = Order,
            Revision = 3,
            Lines = [new UnmovedLine(Product, Requested, Location)]
        },
        [typeof(UnmovedLine)] = () => new UnmovedLine(Product, Requested, Location),
        [typeof(ReleaseStock)] = () => new ReleaseStock(Order),
        [typeof(StockLevelChanged)] = () => new StockLevelChanged
        {
            MessageId = Message,
            CorrelationId = Correlation,
            OccurredAt = Occurred,
            ProductId = Product,
            QuantityAvailable = 17.125m,
            LocationId = Location,
            LocationAvailable = 4.5m
        },
        [typeof(ReserveStock)] = () =>
            new ReserveStock(Order, [new StockLine(Product, 1.25m) { LocationId = Location }]),
        [typeof(StockLine)] = () => new StockLine(Product, 1.25m) { LocationId = Location }
    };

    public override Type[] CommandRoots => [typeof(ReserveStock), typeof(ReleaseStock)];

    public override Type[] JudgedPayloads => [typeof(StockLine)];   // ReserveStock reaches it

    // StockReserved's and StockMoveFailed's — exempt, only an event has either.
    public override Type[] EventPayloads => [typeof(ReservedLine), typeof(UnmovedLine)];

    public override string[] AdditiveMembers =>
    [
        // Absent means the line takes the default allocation, and on an event, published before the member was
        // (ADR-328, ADR-332).
        "Common.Contracts.Inventory.V2.StockLine.LocationId",
        "Common.Contracts.Inventory.V1.StockReserved.Lines",
        "Common.Contracts.Inventory.V2.StockLevelChanged.LocationId",
        "Common.Contracts.Inventory.V2.StockLevelChanged.LocationAvailable"
    ];

    public override (Type Contract, string Member)[] ApprovedCommandMembers =>
    [
        (typeof(ReserveStock), "OrderId"),
        (typeof(ReserveStock), "Lines"),
        (typeof(ReleaseStock), "OrderId"),
        (typeof(StockLine), "ProductId"),
        (typeof(StockLine), "Quantity"),
        (typeof(StockLine), "LocationId")
    ];
}
