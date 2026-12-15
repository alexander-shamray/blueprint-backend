using Common.Application;

namespace Ordering.Application.RegularPurchases.SetRegularPurchaseSettings;

/// <summary>Whether the caller's regular purchases are worked out at all (ADR-353).</summary>
/// <param name="Recorded">Nullable, so a body that leaves it out is refused and never read as a switch-off.</param>
public sealed record SetRegularPurchaseSettingsCommand(bool? Recorded) : ICommand<Result>;
