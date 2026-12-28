using Ordering.Domain.Common;

namespace Ordering.Domain.Orders;

/// <summary>What an order would come to at the current prices, computed without changing it.</summary>
/// <param name="Changed">The lines whose price is not the one held, and no other.</param>
/// <param name="AuthorisationAmount">Every line at its upper bound, as <see cref="Order.AuthorisationAmount"/> is.
/// </param>
/// <param name="Rises">Whether either amount is above the order's: goods sold by weight can cost less as ordered and
/// more at their bound.</param>
public sealed record PriceComparison(
    IReadOnlyList<(OrderLineId Line, decimal Held, decimal Current)> Changed,
    Money Total,
    Money AuthorisationAmount,
    bool Rises);
