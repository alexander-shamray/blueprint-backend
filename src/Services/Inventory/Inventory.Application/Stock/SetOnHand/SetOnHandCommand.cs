using Common.Application;

namespace Inventory.Application.Stock.SetOnHand;

/// <param name="OnHand">Nullable, so an omitted count is a field-keyed 400 rather than a reset to 0.</param>
/// <param name="LocationId">Where the count is; left out, the only location, while there is one (ADR-318).</param>
public sealed record SetOnHandCommand(Guid ProductId, decimal? OnHand, Guid? LocationId = null) : ICommand<Result>;
