using Ordering.Application.Orders;
using Ordering.Domain.Orders;

namespace Ordering.Application.Tests;

/// <summary>The rules a test states, off until it does.</summary>
internal sealed class StatedPriceHold : IPriceHoldRules
{
    public PriceHoldRules Current { get; set; } = PriceHoldRules.Off;
}
