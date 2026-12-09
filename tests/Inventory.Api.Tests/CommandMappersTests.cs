using Common.Application;
using Common.Contracts.Inventory.V1;
using Common.Contracts.Ordering.V1;
using Inventory.Application;
using Inventory.Application.Reservations.ReleaseStock;
using Inventory.Application.Reservations.ReserveStock;
using Inventory.Infrastructure.Messaging;
using Shouldly;
using Xunit;
using V2 = Common.Contracts.Inventory.V2;

namespace Inventory.Api.Tests;

/// <summary>§9.4's mappers for §3.2's Accepts column, called directly to isolate their own refusals.</summary>
public sealed class CommandMappersTests
{
    private static readonly Guid Order = Guid.CreateVersion7();
    private static readonly Guid Product = Guid.CreateVersion7();

    [Fact]
    public void A_well_formed_reserve_maps_to_a_command_with_the_same_order_and_lines()
    {
        ReserveStockMapper mapper = new();
        StockLine[] wire = [new StockLine(Product, 2)];

        ReserveStockCommand command = mapper.Map(new ReserveStock(Order, wire));

        command.OrderId.ShouldBe(Order);
        command.Lines.ShouldHaveSingleItem();
        command.Lines[0].ProductId.Value.ShouldBe(Product);
        command.Lines[0].Quantity.ShouldBe(2);
    }

    [Fact]
    public void Null_lines_are_refused()
    {
        ReserveStockMapper mapper = new();

        Should.Throw<ContractMappingException>(() => mapper.Map(new ReserveStock(Order, null!)));
    }

    [Fact]
    public void Empty_lines_are_refused()
    {
        ReserveStockMapper mapper = new();

        Should.Throw<ContractMappingException>(() => mapper.Map(new ReserveStock(Order, [])));
    }

    [Fact]
    public void A_null_line_is_refused()
    {
        ReserveStockMapper mapper = new();
        StockLine[] wire = [null!];

        Should.Throw<ContractMappingException>(() => mapper.Map(new ReserveStock(Order, wire)));
    }

    [Fact]
    public void A_quantity_below_the_contract_floor_is_refused()
    {
        ReserveStockMapper mapper = new();
        StockLine[] wire = [new StockLine(Product, OrderLimits.MinQuantity - 1)];

        Should.Throw<ContractMappingException>(() => mapper.Map(new ReserveStock(Order, wire)));
    }

    [Fact]
    public void A_quantity_above_the_contract_ceiling_is_refused()
    {
        ReserveStockMapper mapper = new();
        StockLine[] wire = [new StockLine(Product, OrderLimits.MaxQuantity + 1)];

        Should.Throw<ContractMappingException>(() => mapper.Map(new ReserveStock(Order, wire)));
    }

    [Fact]
    public void An_empty_order_id_on_a_reserve_is_refused()
    {
        ReserveStockMapper mapper = new();
        StockLine[] wire = [new StockLine(Product, 1)];

        Should.Throw<ContractMappingException>(() => mapper.Map(new ReserveStock(Guid.Empty, wire)));
    }

    [Fact]
    public void An_empty_product_id_is_refused()
    {
        ReserveStockMapper mapper = new();
        StockLine[] wire = [new StockLine(Guid.Empty, 1)];

        Should.Throw<ContractMappingException>(() => mapper.Map(new ReserveStock(Order, wire)));
    }

    [Fact]
    public void More_lines_than_an_order_can_carry_are_refused()
    {
        ReserveStockMapper mapper = new();
        StockLine[] wire =
        [
            .. Enumerable
                .Range(0, OrderLimits.MaxLines + 1)
                .Select(_ => new StockLine(Guid.CreateVersion7(), 1))
        ];

        Should.Throw<ContractMappingException>(() => mapper.Map(new ReserveStock(Order, wire)));
    }

    [Fact]
    public void A_repeated_product_is_refused()
    {
        ReserveStockMapper mapper = new();
        StockLine[] wire = [new StockLine(Product, 1), new StockLine(Product, 1)];

        Should.Throw<ContractMappingException>(() => mapper.Map(new ReserveStock(Order, wire)));
    }

    [Fact]
    public void A_fractional_version_2_reserve_maps_to_its_command()
    {
        ReserveStockCommand command =
            new ReserveStockV2Mapper().Map(new V2.ReserveStock(Order, [new V2.StockLine(Product, 1.25m)]));

        command.OrderId.ShouldBe(Order);
        command.Lines.ShouldHaveSingleItem().ProductId.Value.ShouldBe(Product);
        command.Lines[0].Quantity.ShouldBe(1.25m);
    }

    /// <summary>Each version 2 reserve refused, by name; the last for a place the column would round away.</summary>
    private static readonly Dictionary<string, V2.ReserveStock> Refused = new()
    {
        ["null lines"] = new(Order, null!),
        ["no lines"] = new(Order, []),
        ["a null line"] = new(Order, [null!]),
        ["an empty order"] = new(Guid.Empty, [new V2.StockLine(Product, 1m)]),
        ["an empty product"] = new(Order, [new V2.StockLine(Guid.Empty, 1m)]),
        ["below the floor"] = new(Order, [new V2.StockLine(Product, OrderLimits.MinQuantity - 1)]),
        ["above the ceiling"] = new(Order, [new V2.StockLine(Product, OrderLimits.MaxQuantity + 1)]),
        ["a repeated product"] = new(Order, [new V2.StockLine(Product, 1m), new V2.StockLine(Product, 1m)]),
        ["a fourth decimal place"] = new(Order, [new V2.StockLine(Product, 1.2345m)])
    };

    public static TheoryData<string> RefusedNames => new(Refused.Keys);

    [Theory]
    [MemberData(nameof(RefusedNames))]
    public void A_version_2_reserve_is_refused_where_version_1_is_and_finer_than_its_column(string name) =>
        Should.Throw<ContractMappingException>(() => new ReserveStockV2Mapper().Map(Refused[name]), name);

    [Fact]
    public void A_well_formed_release_maps_to_a_command_with_the_same_order_id()
    {
        ReleaseStockMapper mapper = new();

        ReleaseStockCommand command = mapper.Map(new ReleaseStock(Order));

        command.OrderId.ShouldBe(Order);
        command.Origin.ShouldBe(CommandOrigin.System);
    }

    [Fact]
    public void An_empty_order_id_on_a_release_is_refused()
    {
        ReleaseStockMapper mapper = new();

        Should.Throw<ContractMappingException>(() => mapper.Map(new ReleaseStock(Guid.Empty)));
    }
}
