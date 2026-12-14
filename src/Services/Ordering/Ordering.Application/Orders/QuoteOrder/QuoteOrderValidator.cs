using Ordering.Application.Orders.Pricing;

namespace Ordering.Application.Orders.QuoteOrder;

/// <summary>The order's own rules over its content, so a quote refuses what the order will (§6.4).</summary>
public sealed class QuoteOrderValidator : OrderContentValidator<QuoteOrderQuery>;
