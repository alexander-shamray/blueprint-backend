using Common.Application;

namespace Inventory.Application.Locations.SetLocationEnabled;

/// <summary>Start or stop counting a location's stock towards availability and new reservations (ADR-321).</summary>
/// <remarks><c>Enabled</c> is nullable, so an omitted flag is a field-keyed 400 (§10.5) rather than a false.</remarks>
public sealed record SetLocationEnabledCommand(Guid LocationId, bool? Enabled) : ICommand<Result>;
