using System.Globalization;
using Inventory.Application.Stock.ImportStock;
using Inventory.Domain.Locations;
using Inventory.Domain.Stock;
using Microsoft.OpenApi;
using Shouldly;
using Xunit;

namespace ErpSimulator.Tests;

/// <summary>The limits Inventory holds for the stock the protocol hands it.</summary>
public sealed partial class ProtocolDocumentTests
{
    [Fact]
    public async Task Every_width_of_a_stock_record_is_the_one_Inventory_holds()
    {
        IDictionary<string, IOpenApiSchema> schemas = (await Protocol.DocumentAsync()).Components!.Schemas!;

        schemas["Batch"].MaxLength.ShouldBe(StockBatch.MaxBatchCodeLength);
        (await Protocol.ParameterAsync("LocationCode")).MaxLength.ShouldBe(Location.MaxCodeLength);
    }

    [Fact]
    public async Task A_page_of_stock_is_no_longer_than_the_import_it_is_handed_to_takes()
    {
        int stock = int.Parse((await Protocol.ParameterAsync("StockLimit")).Maximum!, CultureInfo.InvariantCulture);

        stock.ShouldBe(ImportStockCommand.MaxRecords);
    }
}
