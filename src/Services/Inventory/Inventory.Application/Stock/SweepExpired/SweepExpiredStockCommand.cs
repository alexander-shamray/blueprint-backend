using Common.Application;

namespace Inventory.Application.Stock.SweepExpired;

/// <summary>The expiry sweep's pass; its value says whether the pass stopped at its bound (ADR-328).</summary>
public sealed record SweepExpiredStockCommand : ICommand<Result<bool>>;
