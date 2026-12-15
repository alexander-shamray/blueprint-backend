using Common.Application;

namespace Ordering.Application.Carts.Sharing.SettleDifference;

/// <summary>Takes one difference of a returned copy into the caller's cart, or leaves it out (ADR-355).</summary>
/// <param name="Apply">Nullable, so a body that leaves it out is refused and never read as ignoring.</param>
public sealed record SettleDifferenceCommand(Guid ReturnedCartId, Guid ProductId, bool? Apply) : ICommand<Result>;
