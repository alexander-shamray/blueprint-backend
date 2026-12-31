using Microsoft.OpenApi;
using Shouldly;
using Xunit;

namespace ErpSimulator.Tests;

/// <summary>What docs/protocols/erp-exchange-v1.yaml promises beside the platform's own limits, and what it keeps
/// out of a sale.</summary>
public sealed partial class ProtocolDocumentTests
{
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
}
