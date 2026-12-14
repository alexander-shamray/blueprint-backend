using Ordering.Application.Orders.PlaceOrder;

namespace Ordering.Application.Orders.Pricing;

/// <summary>The content a quote and an order share, judged by the same rules (ADR-345).</summary>
public interface IOrderContent
{
    IReadOnlyList<PlaceOrderItem> Items { get; }

    AddressDto ShippingAddress { get; }

    string Currency { get; }

    /// <summary>What the customer typed in for a discount; null for none.</summary>
    IReadOnlyList<string>? Codes { get; }

    /// <summary>What the customer adds for the courier, in <see cref="Currency"/>; null or zero for none.</summary>
    decimal? Tip { get; }
}
