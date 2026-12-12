using Common.Application;

namespace Inventory.Application.Stock;

public static class StockErrors
{
    public static readonly Error NotFound =
        Error.NotFound("stock.not_found", "No stock record for that product.");

    public static readonly Error BelowReserved =
        Error.Rule("stock.below_reserved", "A location cannot be counted to sell less than it has committed.");

    // A count left unplaced among several locations could land on any of them (ADR-318).
    public static readonly Error LocationRequired =
        Error.Rule("stock.location_required", "There is more than one location, so the count names one.");

    // An external location's figure is its import's, and a count by hand would be overwritten (ADR-321).
    public static readonly Error CountedElsewhere =
        Error.Rule("stock.counted_elsewhere", "The location's stock is counted by another system, not by hand.");

    // The same rule from the other side: a local location's figure is the platform's own (ADR-332).
    public static readonly Error CountedHere =
        Error.Rule("stock.counted_here", "The location's stock is counted on the platform, so no import sets it.");
}
