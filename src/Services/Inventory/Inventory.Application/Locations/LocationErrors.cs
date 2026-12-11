using Common.Application;
using Inventory.Domain.Locations;

namespace Inventory.Application.Locations;

/// <summary>Every <see cref="Error"/> Inventory's location slice returns, constructed here alone (§10.5).</summary>
public static class LocationErrors
{
    public static readonly Error NotFound =
        Error.NotFound("location.not_found", "No location with that id.");

    public static readonly Error CodeTaken =
        Error.Rule("location.code_taken", "Another location has that code.");

    /// <summary>The list is read whole, so its size is a bound rather than a page (ADR-317).</summary>
    public static readonly Error Full =
        Error.Rule("location.full", $"There are already {Location.MaxLocations} locations.");

    // ADR-321: a location never starts counting figures nobody has confirmed lately.
    public static readonly Error Unconfirmed =
        Error.Rule("location.unconfirmed", "The location's stock has not been confirmed recently enough to count.");

    // ADR-321: the source moves only while the location counts nothing and holds nothing.
    public static readonly Error Enabled =
        Error.Rule("location.enabled", "A location's stock source changes only while it is disabled.");

    public static readonly Error Committed =
        Error.Rule(
            "location.committed",
            "A location's stock source changes only while nothing there is committed or held.");
}
