// Removed with: Ordering
using System.Text.Json.Nodes;
using Common.Application;
using Common.Assistant.Tools;
using Web.Bff.Orders;
using static Web.Bff.Assistant.ToolAnswer;

namespace Web.Bff.Assistant;

/// <summary>The assistant's reads of the customer's orders, from ADR-051's projection by subject (ADR-151).</summary>
public sealed class CustomerReadTools(OrderReader orders, ILogger<CustomerReadTools> log) : CustomerToolSource(log)
{
    public const string ListOrders = "list_orders";

    public const string GetOrder = "get_order";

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
            _ => Refused("unknown_tool")
        };

    protected override string Unavailable(string name, Exception failure) => "orders_unavailable";

    private async Task<ToolOutcome> OrderAsync(Guid customer, JsonObject input, CancellationToken cancellationToken)
    {
        if (!TryGuid(input, "order_id", out Guid order))
            return Refused("order_id_not_a_uuid");

        Result<OrderDetail> detail = await orders.FindAsync(customer, order, locale: null, cancellationToken);

        // Another customer's order answers as an unknown one does, as GetOrder's 404 (§10.7).
        return detail.IsSuccess ? Found(detail.Value) : Refused("order_not_found");
    }
}
