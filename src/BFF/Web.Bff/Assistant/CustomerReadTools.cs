using System.Text.Json.Nodes;
using Common.Application;
using Common.Assistant.Tools;
using Grpc.Net.ClientFactory;
using Ordering.Purchases.V1;
using Web.Bff.Orders;
using static Web.Bff.Assistant.ToolAnswer;

namespace Web.Bff.Assistant;

/// <summary>The customer assistant's read tools, each scoped to the caller the core passes (ADR-151).</summary>
/// <remarks>
/// The order tools read ADR-051's projection by subject, and the regular purchases §9.7's hop under the customer's own
/// token (ADR-365).
/// </remarks>
public sealed class CustomerReadTools(
    OrderReader orders,
    GrpcClientFactory clients,
    ILogger<CustomerReadTools> log) : CustomerToolSource(log)
{
    public const string ListOrders = "list_orders";

    public const string GetOrder = "get_order";

    public const string ListRegularPurchases = "list_regular_purchases";

    /// <summary>The most recent orders <c>list_orders</c> returns; older ones are the web client's to page.</summary>
    public const int ListLimit = 10;

    public override IReadOnlyList<ToolDescriptor> Tools { get; } =
    [
        new(
            ListOrders,
            "List my orders",
            $"The signed-in customer's {ListLimit} most recent orders: each one's id, status, timeline, total and " +
            "lines.",
            Schema(new JsonObject()),
            Reads,
            ToolSide.Server),
        new(
            GetOrder,
            "Get one of my orders",
            "One of the signed-in customer's orders by id: its status, timeline, lines, payment and shipment, " +
            "including a tracking number once the carrier has one.",
            Schema(new JsonObject { ["order_id"] = Uuid("The order's id, as list_orders returns it.") }, "order_id"),
            Reads,
            ToolSide.Server),
        new(
            ListRegularPurchases,
            "What I buy regularly",
            $"At most {RegularPurchaseList.MaxProducts} products the signed-in customer buys again and again, what " +
            "is running out first: each one's id, name, unit, how often and how much they buy, and runsOutAt, an " +
            "estimate from their earlier orders. supply is running_out, stocked or lapsed, which they seem to have " +
            "stopped buying. leftOut counts the rest. recorded false means they switched this off.",
            Schema(new JsonObject()),
            Reads,
            ToolSide.Server)
    ];

    protected override async Task<ToolOutcome> AnswerAsync(
        string name,
        JsonObject input,
        Guid customer,
        CancellationToken cancellationToken) =>
        name switch
        {
            ListOrders => Found(
                await orders.ListAsync(customer, cursor: null, ListLimit, locale: null, cancellationToken)),
            GetOrder => await OrderAsync(customer, input, cancellationToken),
            ListRegularPurchases => await RegularPurchaseList.AnswerAsync(
                clients.CreateClient<RegularPurchases.RegularPurchasesClient>(RegularPurchasesHop.ClientName),
                cancellationToken),
            _ => Refused("unknown_tool")
        };

    protected override string Unavailable(string name, Exception failure) =>
        name switch
        {
            ListRegularPurchases => "ordering_unavailable",
            _ => "orders_unavailable"
        };

    private async Task<ToolOutcome> OrderAsync(Guid customer, JsonObject input, CancellationToken cancellationToken)
    {
        if (!TryGuid(input, "order_id", out Guid order))
            return Refused("order_id_not_a_uuid");

        Result<OrderDetail> detail = await orders.FindAsync(customer, order, locale: null, cancellationToken);

        // Another customer's order answers as an unknown one does, as GetOrder's 404 (§10.7).
        return detail.IsSuccess ? Found(detail.Value) : Refused("order_not_found");
    }
}
