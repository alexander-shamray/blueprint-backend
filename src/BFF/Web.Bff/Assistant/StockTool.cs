// Removed with: Inventory
using System.Text.Json.Nodes;
using Common.Assistant.Tools;
using Grpc.Net.ClientFactory;
using Inventory.Stock.V1;
using static Web.Bff.Assistant.ToolAnswer;

namespace Web.Bff.Assistant;

/// <summary>The assistant's read of whether a product is in stock, over ADR-154's hop.</summary>
public sealed class StockTool(GrpcClientFactory clients, ILogger<StockTool> log) : CustomerToolSource(log)
{
    public const string GetStock = "get_stock";

    private const string InventoryUnavailable = "inventory_unavailable";

    public override IReadOnlyList<ToolDescriptor> Tools { get; } =
    [
        new(
            GetStock,
            "Is a product in stock",
            "Whether a product can be bought now: in stock or not, never how many. Nothing comes back for a " +
            "product Inventory holds no stock for, which is not the same as out of stock.",
            Schema(
                new JsonObject { ["product_id"] = Uuid(ProductId) },
                "product_id"),
            Reads,
            ToolSide.Server)
    ];

    public override string Guidance => $"{GetStock} also reads whether a product is in stock, and never how many.";

    protected override async Task<ToolOutcome> AnswerAsync(
        string name,
        JsonObject input,
        Guid customer,
        CancellationToken cancellationToken)
    {
        if (name != GetStock)
            return Refused("unknown_tool");

        if (!TryGuid(input, "product_id", out Guid product))
            return Refused("product_id_not_a_uuid");

        Stock.StockClient stock = clients.CreateClient<Stock.StockClient>(StockHop.ClientName);
        GetAvailabilityRequest request = new();
        request.ProductId.Add(product.ToString());

        GetAvailabilityReply reply = await stock.GetAvailabilityAsync(request, cancellationToken: cancellationToken);

        // An empty reply is the one answer that is no fault: Inventory holds no stock row for this product.
        if (reply.Availability.Count == 0)
            return Refused("stock_not_known");

        // §9.7's rule 6, as the price is checked: a reply that breaks stock.proto is Inventory's fault, not an answer.
        if (reply.Availability is not [{ } availability] ||
            !Guid.TryParse(availability.ProductId, out Guid answered) || answered != product)
        {
            return Refused(InventoryUnavailable);
        }

        return Found(new { ProductId = product, availability.InStock });
    }

    protected override string Unavailable(string name, Exception failure) => InventoryUnavailable;
}
