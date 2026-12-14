using Common.Application;
using Ordering.Application.Orders.PlaceOrder;
using Ordering.Application.Orders.Pricing;

namespace Ordering.Application.Orders.QuoteOrder;

/// <summary>What an order of this content would cost if it were placed now (ADR-345).</summary>
public sealed record QuoteOrderQuery(
    IReadOnlyList<PlaceOrderItem> Items,
    AddressDto ShippingAddress,
    string Currency,
    IReadOnlyList<string>? Codes = null,
    decimal? Tip = null) : IQuery<Result<OrderQuote>>, IOrderContent;
