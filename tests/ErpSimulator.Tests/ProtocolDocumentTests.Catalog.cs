using System.Globalization;
using Catalog.Application.Products.ImportPrices;
using Catalog.Application.Products.ImportProducts;
using Catalog.Application.Products.PublishProduct;
using Catalog.Domain.Products;
using Microsoft.OpenApi;
using Shouldly;
using Xunit;

namespace ErpSimulator.Tests;

/// <summary>The limits Catalog holds for the products and prices the protocol hands it.</summary>
public sealed partial class ProtocolDocumentTests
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
    }

    [Fact]
    public async Task A_page_is_no_longer_than_the_import_it_is_handed_to_takes()
    {
        int catalogue = int.Parse(
            (await Protocol.ParameterAsync("CatalogueLimit")).Maximum!,
            CultureInfo.InvariantCulture);

        TakesProducts(catalogue).ShouldBeTrue();
        TakesProducts(catalogue + 1).ShouldBeFalse();
        TakesPrices(catalogue).ShouldBeTrue();
        TakesPrices(catalogue + 1).ShouldBeFalse();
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
}
