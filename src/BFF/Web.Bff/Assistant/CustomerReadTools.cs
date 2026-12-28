using System.Text.Json.Nodes;
using Catalog.Pricing.V1;
using Common.Application;
using Common.Assistant.Tools;
using Grpc.Core;
using Grpc.Net.ClientFactory;
using Inventory.Stock.V1;
using Ordering.Purchases.V1;
using Web.Bff.Orders;
using static Web.Bff.Assistant.ToolAnswer;

namespace Web.Bff.Assistant;

/// <summary>The customer assistant's read tools, each scoped to the caller the core passes (ADR-151).</summary>
/// <remarks>
/// The order tools read ADR-051's projection by subject and the others use §9.7's hops, the regular purchases alone
/// under the customer's own token (ADR-365). A refusal is a result, never an exception.
/// </remarks>
public sealed partial class CustomerReadTools(
    OrderReader orders,
    GrpcClientFactory clients,
    ILogger<CustomerReadTools> log) : IToolSource
{
    public const string ListOrders = "list_orders";

    public const string GetOrder = "get_order";

    public const string GetProduct = "get_product";

    public const string GetStock = "get_stock";

    public const string SearchProducts = "search_products";

    public const string ProposeCart = "propose_cart";

    public const string ListRegularPurchases = "list_regular_purchases";

    /// <summary>The most recent orders <c>list_orders</c> returns; older ones are the web client's to page.</summary>
    public const int ListLimit = 10;

    /// <summary>The most products <c>search_products</c> answers, enough to choose from in one reply.</summary>
    public const int SearchLimit = 10;

    private const string ProductId = "The product's id, as search_products or an order line carries it.";

    private static readonly ToolAnnotations Reads = new(
        ReadOnlyHint: true,
        DestructiveHint: false,
        IdempotentHint: true,
        OpenWorldHint: false);

    // CA1848 (ADR-019). The type and not the exception: its message can carry the customer's data (§13.4).
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Warning,
        Message = "The assistant's tool {Tool} answered a refusal after a {Fault}.")]
    private static partial void ToolFailed(ILogger logger, string tool, string fault);

    public IReadOnlyList<ToolDescriptor> Tools { get; } =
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
            GetProduct,
            "Get a product",
            "A product's catalogue name, its price in one currency, and the unit and step it is sold in. Nothing " +
            "comes back for a product that is withdrawn, unknown, or not sold in that currency.",
            Schema(
                new JsonObject
                {
                    ["product_id"] = Uuid(ProductId),
                    ["currency"] = Currency()
                },
                "product_id",
                "currency"),
            Reads,
            ToolSide.Server),
        new(
            GetStock,
            "Is a product in stock",
            "Whether a product can be bought now: in stock or not, never how many. Nothing comes back for a " +
            "product Inventory holds no stock for, which is not the same as out of stock.",
            Schema(
                new JsonObject { ["product_id"] = Uuid(ProductId) },
                "product_id"),
            Reads,
            ToolSide.Server),
        new(
            SearchProducts,
            "Search the shop's products",
            $"At most {SearchLimit} products on sale in one currency whose names match a few words, the newest " +
            "first: each one's id, name, price, unit and quantityStep. Typos are read as what they were meant to " +
            "be, and correctedQuery says so. Search for one kind of product at a time.",
            Schema(
                new JsonObject
                {
                    ["query"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "The words to look for in a product's name, such as oat milk."
                    },
                    ["currency"] = Currency()
                },
                "query",
                "currency"),
            Reads,
            ToolSide.Server),
        new(
            ProposeCart,
            "Suggest products for my cart",
            $"Shows the customer 1 to {CartProposal.MaxLines} products with quantities, priced by the shop, for " +
            "them to accept or ignore. It changes no cart. Nothing is shown when the result is an error, which " +
            "names the products it is about.",
            Schema(
                new JsonObject
                {
                    ["currency"] = Currency(),
                    ["lines"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "Each product once.",
                        ["items"] = Schema(
                            new JsonObject
                            {
                                ["product_id"] = Uuid(ProductId),
                                ["quantity"] = new JsonObject
                                {
                                    ["type"] = "number",
                                    ["description"] =
                                        "How much of the product the cart holds once the customer accepts, whatever " +
                                        "it holds now: above zero, and a multiple of the product's quantityStep."
                                }
                            },
                            "product_id",
                            "quantity")
                    }
                },
                "currency",
                "lines"),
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

    public async ValueTask<ToolOutcome> InvokeAsync(
        string name,
        JsonObject input,
        ToolContext context,
        CancellationToken cancellationToken)
    {
        // The core's caller is this host's subject, so a tool never reads another customer's rows (§10.7).
        if (!Guid.TryParse(context.Caller.Id, out Guid customer))
            return Refused("no_customer");

        try
        {
            return name switch
            {
                ListOrders => Found(
                    await orders.ListAsync(customer, cursor: null, ListLimit, locale: null, cancellationToken)),
                GetOrder => await OrderAsync(customer, input, cancellationToken),
                GetProduct => await ProductAsync(input, cancellationToken),
                GetStock => await StockAsync(input, cancellationToken),
                SearchProducts => await SearchAsync(input, cancellationToken),
                ProposeCart => await CartProposal.AnswerAsync(PricingClient(), input, cancellationToken),
                ListRegularPurchases => await RegularPurchaseList.AnswerAsync(
                    clients.CreateClient<RegularPurchases.RegularPurchasesClient>(RegularPurchasesHop.ClientName),
                    cancellationToken),
                _ => Refused("unknown_tool")
            };
        }
        catch (RpcException e) when (e.StatusCode == StatusCode.Cancelled &&
                                     cancellationToken.IsCancellationRequested)
        {
            // gRPC reports a cancelled call as an RpcException, so the core's timeout and cancel branches see it as
            // the cancellation it is, not as a hop that is down.
            throw new OperationCanceledException(e.Message, e, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            ToolFailed(log, name, Fault(e));

            // A code, not the message the core would pass on: a database's text is no customer's to send (ADR-151).
            return Refused(
                (name, e) switch
                {
                    (ListRegularPurchases, _) => "ordering_unavailable",
                    (GetStock, RpcException) => "inventory_unavailable",
                    (_, RpcException) => "catalog_unavailable",
                    _ => "orders_unavailable"
                });
        }
    }

    // The status too, since every hop's failure is the one type.
    private static string Fault(Exception e) =>
        e is RpcException rpc ? $"{nameof(RpcException)} ({rpc.StatusCode})" : e.GetType().Name;

    private async Task<ToolOutcome> StockAsync(JsonObject input, CancellationToken cancellationToken)
    {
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
            return Refused("inventory_unavailable");
        }

        return Found(new { ProductId = product, availability.InStock });
    }

    private async Task<ToolOutcome> OrderAsync(Guid customer, JsonObject input, CancellationToken cancellationToken)
    {
        if (!TryGuid(input, "order_id", out Guid order))
            return Refused("order_id_not_a_uuid");

        Result<OrderDetail> detail = await orders.FindAsync(customer, order, locale: null, cancellationToken);

        // Another customer's order answers as an unknown one does, as GetOrder's 404 (§10.7).
        return detail.IsSuccess ? Found(detail.Value) : Refused("order_not_found");
    }

    private async Task<ToolOutcome> ProductAsync(JsonObject input, CancellationToken cancellationToken)
    {
        if (!TryGuid(input, "product_id", out Guid product))
            return Refused("product_id_not_a_uuid");

        if (!TryCurrency(input, out string currency))
            return Refused("currency_not_an_iso_code");

        GetPricesRequest request = new() { Currency = currency };
        request.ProductId.Add(product.ToString());

        GetPricesReply reply = await PricingClient().GetPricesAsync(request, cancellationToken: cancellationToken);

        // An empty reply is the one answer that is no fault: withdrawn, unknown, or not sold in this currency.
        if (reply.Price.Count == 0)
            return Refused("product_not_offered");

        // §9.7's rule 6, as the quote checks it: a reply that breaks pricing.proto is Catalog's fault, not a price.
        return reply.Price is [{ } price] && PricedProduct.Of(price, currency) is { } priced &&
            priced.ProductId == product
            ? Found(priced)
            : Refused("catalog_unavailable");
    }

    private async Task<ToolOutcome> SearchAsync(JsonObject input, CancellationToken cancellationToken)
    {
        if (!TryText(input, "query", out string query) || string.IsNullOrWhiteSpace(query))
            return Refused("query_missing");

        if (!TryCurrency(input, out string currency))
            return Refused("currency_not_an_iso_code");

        SearchPricesReply reply;

        try
        {
            reply = await PricingClient().SearchPricesAsync(
                new SearchPricesRequest { Query = query, Currency = currency, Limit = SearchLimit },
                cancellationToken: cancellationToken);
        }
        catch (RpcException e) when (e.StatusCode == StatusCode.InvalidArgument)
        {
            // The currency and the limit are in bounds here, so what Catalog refused is the length of the words.
            return Refused("query_too_long");
        }

        PricedProduct?[] products = [.. reply.Price.Select(p => PricedProduct.Of(p, currency))];

        string? corrected = reply.HasCorrectedQuery ? reply.CorrectedQuery : null;

        return products.Contains(null)
            ? Refused("catalog_unavailable")
            : Found(new { Products = products, CorrectedQuery = corrected });
    }

    private Pricing.PricingClient PricingClient() =>
        clients.CreateClient<Pricing.PricingClient>(PricingHop.ClientName);

    private static JsonObject Schema(JsonObject properties, params string[] required) =>
        new()
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JsonArray([.. required.Select(r => (JsonNode)r)]),
            ["additionalProperties"] = false
        };

    private static JsonObject Currency() =>
        new()
        {
            ["type"] = "string",
            ["pattern"] = "^[A-Za-z]{3}$",
            ["description"] = "An ISO 4217 code, such as the currency of the customer's orders."
        };

    private static JsonObject Uuid(string description) =>
        new() { ["type"] = "string", ["format"] = "uuid", ["description"] = description };
}
