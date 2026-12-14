namespace Ordering.Application.Orders.Pricing;

/// <summary>What <c>PlaceOrderPricing</c> found, handed to the handler inside the transaction (ADR-347).</summary>
/// <remarks>Scoped, as the command is; read again unchanged where the execution strategy replays the unit (§6.3).
/// </remarks>
public sealed class PricedOrderContext
{
    public PricedOrder? Priced { get; internal set; }
}
