using System.Globalization;
using Catalog.Application.Products.ImportPrices;
using Catalog.Application.Products.ImportProducts;
using Catalog.Application.Products.PublishProduct;
using Catalog.Domain.Products;
using Inventory.Application.Stock.ImportStock;
using Inventory.Domain.Locations;
using Inventory.Domain.Stock;
using Microsoft.OpenApi;
using Shouldly;
using Xunit;

namespace ErpSimulator.Tests;

/// <summary>What docs/protocols/erp-exchange-v1.yaml promises beside the platform's own limits, and what it keeps
/// out of a sale.</summary>
public sealed class ProtocolDocumentTests
{
    [Fact]
    public async Task Every_width_is_the_one_its_owner_holds()
    {
        IDictionary<string, IOpenApiSchema> schemas = (await Protocol.DocumentAsync()).Components!.Schemas!;
        IDictionary<string, IOpenApiSchema> product = schemas["Product"].Properties!;

        schemas["ExternalId"].MaxLength.ShouldBe(Catalog.Domain.Products.Product.MaxExternalIdLength);
        product["accountingName"].MaxLength.ShouldBe(PublishProductValidator.MaxNameLength);
        product["barcodes"].MaxItems.ShouldBe(Catalog.Domain.Products.Product.MaxBarcodes);
        product["barcodes"].Items!.MaxLength.ShouldBe(ProductBarcode.MaxLength);
        schemas["Batch"].MaxLength.ShouldBe(StockBatch.MaxBatchCodeLength);
        (await ParameterAsync("LocationCode")).MaxLength.ShouldBe(Location.MaxCodeLength);
    }

    [Fact]
    public async Task A_page_is_no_longer_than_the_import_it_is_handed_to_takes()
    {
        int stock = int.Parse((await ParameterAsync("StockLimit")).Maximum!, CultureInfo.InvariantCulture);
        int catalogue = int.Parse((await ParameterAsync("CatalogueLimit")).Maximum!, CultureInfo.InvariantCulture);

        stock.ShouldBe(ImportStockCommand.MaxRecords);
        TakesProducts(catalogue).ShouldBeTrue();
        TakesProducts(catalogue + 1).ShouldBeFalse();
        TakesPrices(catalogue).ShouldBeTrue();
        TakesPrices(catalogue + 1).ShouldBeFalse();
    }

    // Whole lists, so that a member added later is looked at here for whose data it is.
    [Theory]
    [InlineData("Document", "orderId,packedAt,currency,pricesIncludeTax,totalMinor,lines,charges")]
    [InlineData(
        "Line",
        "externalId,quantity,unit,unitPriceMinor,amountMinor,discountMinor,taxCategory,taxRate,taxMinor,batches")]
    [InlineData("TakenBatch", "batch,quantity")]
    [InlineData("Charge", "kind,amountMinor,discountMinor,taxCategory,taxRate,taxMinor")]
    [InlineData("Status", "status,occurredAt")]
    public async Task A_sale_and_its_status_name_and_locate_no_customer(string schema, string members)
    {
        IOpenApiSchema documented = (await Protocol.DocumentAsync()).Components!.Schemas![schema];

        documented.Properties!.Keys.ShouldBe(members.Split(','), ignoreOrder: true);
        documented.Required!.ShouldBe(members.Split(','), ignoreOrder: true);
    }

    private static bool TakesProducts(int count) =>
        new ImportProductsValidator()
            .Validate(new ImportProductsCommand(
                Guid.NewGuid(),
                [.. Enumerable.Repeat(new ProductRecord("A", null, null, null, null, true), count)]))
            .IsValid;

    private static bool TakesPrices(int count) =>
        new ImportPricesValidator()
            .Validate(new ImportPricesCommand(
                Guid.NewGuid(),
                [.. Enumerable.Repeat(new PriceRecord("A", 1m, "EUR"), count)]))
            .IsValid;

    private static async Task<IOpenApiSchema> ParameterAsync(string name) =>
        (await Protocol.DocumentAsync()).Components!.Parameters![name].Schema!;
}
