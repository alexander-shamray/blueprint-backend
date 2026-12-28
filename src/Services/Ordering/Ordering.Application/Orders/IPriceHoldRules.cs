using Ordering.Domain.Orders;

namespace Ordering.Application.Orders;

/// <summary>How long a price is held, as an operator says now.</summary>
public interface IPriceHoldRules
{
    /// <summary>Read once for one decision, since the next read may answer differently.</summary>
    PriceHoldRules Current { get; }
}
