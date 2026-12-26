using Catalog.Application.Products.GetBoundProduct;
using Catalog.Application.Products.ImportPrices;
using Catalog.Application.Products.ImportProducts;
using Catalog.Application.Products.Imports;
using Common.Application;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>What refuses an import's whole call, and that a value refused alone does not (ADR-362).</summary>
public class ImportValidatorTests
{
    private static readonly ImportProductsValidator Products = new();

    private static readonly ImportPricesValidator Prices = new();

    private static readonly GetBoundProductValidator Lookup = new();

    private static readonly ProductRecord Lamp = new("000-1742", "LAMP", "C62", [], true, false);

    private static readonly PriceRecord Price = new("000-1742", 1m, "EUR");

    private static ImportProductsCommand Of(params ProductRecord[] records) => new(Guid.CreateVersion7(), records);

    private static ImportPricesCommand Of(params PriceRecord[] records) => new(Guid.CreateVersion7(), records);

    [Fact]
    public void A_page_at_its_bound_passes_as_do_values_a_record_is_refused_alone_for()
    {
        Products.Validate(Of([.. Enumerable.Repeat(Lamp, 500)])).IsValid.ShouldBeTrue();
        Prices.Validate(Of([.. Enumerable.Repeat(Price, 500)])).IsValid.ShouldBeTrue();
        Products.Validate(Of(Lamp with { ExternalId = "", AccountingName = "", Unit = "XXX" })).IsValid.ShouldBeTrue();
        Prices.Validate(Of(Price with { ExternalId = "", Amount = -1m, Currency = "" })).IsValid.ShouldBeTrue();
        Products.Validate(Of(new ProductRecord("000-1742", null, null, null, null, true)))
            .IsValid.ShouldBeTrue("a deletion needs its identifier alone");
        Products.Validate(new ImportProductsCommand(Guid.CreateVersion7(), [])).IsValid.ShouldBeTrue();
    }

    public static TheoryData<string, ImportProductsCommand> InvalidProducts() => new()
    {
        { "SellerId", Of(Lamp) with { SellerId = Guid.Empty } },
        { "Records", Of(Lamp) with { Records = null } },
        { "Records", Of([null!, .. Enumerable.Repeat(Lamp with { Unit = null }, 500)]) },
        { "Records[0]", Of([(ProductRecord)null!]) },
        { "Records[0].ExternalId", Of(Lamp with { ExternalId = null! }) },
        { "Records[0].AccountingName", Of(Lamp with { AccountingName = null }) },
        { "Records[0].Unit", Of(Lamp with { Unit = null }) },
        { "Records[0].Barcodes", Of(Lamp with { Barcodes = null }) },
        { "Records[0].ForSale", Of(Lamp with { ForSale = null }) },
        { "Records[0].Deleted", Of(Lamp with { Deleted = null }) }
    };

    [Theory]
    [MemberData(nameof(InvalidProducts))]
    public void A_products_page_of_the_wrong_shape_is_refused_by_field(string field, ImportProductsCommand command) =>
        Products.Validate(command).Errors.Select(e => e.PropertyName).ShouldBe([field]);

    public static TheoryData<string, ImportPricesCommand> InvalidPrices() => new()
    {
        { "SellerId", Of(Price) with { SellerId = Guid.Empty } },
        { "Records", Of(Price) with { Records = null } },
        { "Records", Of([null!, .. Enumerable.Repeat(Price with { Amount = null }, 500)]) },
        { "Records[0]", Of([(PriceRecord)null!]) },
        { "Records[0].ExternalId", Of(Price with { ExternalId = null! }) },
        { "Records[0].Amount", Of(Price with { Amount = null }) },
        { "Records[0].Currency", Of(Price with { Currency = null! }) }
    };

    [Theory]
    [MemberData(nameof(InvalidPrices))]
    public void A_prices_page_of_the_wrong_shape_is_refused_by_field(string field, ImportPricesCommand command) =>
        Prices.Validate(command).Errors.Select(e => e.PropertyName).ShouldBe([field]);

    [Fact]
    public void A_lookup_needs_a_seller_and_an_identifier_a_product_could_have()
    {
        Lookup.Validate(new GetBoundProductQuery(Guid.CreateVersion7(), "a/b")).IsValid.ShouldBeTrue();
        Lookup.Validate(new GetBoundProductQuery(Guid.Empty, "a/b")).IsValid.ShouldBeFalse();
        Lookup.Validate(new GetBoundProductQuery(Guid.CreateVersion7(), "")).IsValid.ShouldBeFalse();
        Lookup.Validate(new GetBoundProductQuery(Guid.CreateVersion7(), "a ")).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void A_command_that_spans_units_of_work_has_a_handler_that_holds_the_dispatcher_alone()
    {
        // No unit is open around such a handler (§6.3), so anything else it held would read or write outside one.
        Type[] handlers =
        [
            .. typeof(ImportResult).Assembly
                .GetTypes()
                .Where(t => t.GetInterfaces().Any(i =>
                    i.IsGenericType &&
                    i.GetGenericTypeDefinition() == typeof(ICommandHandler<,>) &&
                    typeof(ISpansUnitsOfWork).IsAssignableFrom(i.GetGenericArguments()[0])))
        ];

        handlers.ShouldBe([typeof(ImportProductsHandler), typeof(ImportPricesHandler)], ignoreOrder: true);
        foreach (Type handler in handlers)
        {
            handler.GetConstructors().ShouldHaveSingleItem().GetParameters().Select(p => p.ParameterType)
                .ShouldBe([typeof(IDispatcher)]);
        }
    }
}
