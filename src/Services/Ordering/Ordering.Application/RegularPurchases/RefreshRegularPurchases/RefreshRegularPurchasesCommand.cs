using Common.Application;

namespace Ordering.Application.RegularPurchases.RefreshRegularPurchases;

/// <summary>Brings the profile of the order's customer up to date with their orders (ADR-353).</summary>
public sealed record RefreshRegularPurchasesCommand(Guid OrderId) : ICommand<Result>;
