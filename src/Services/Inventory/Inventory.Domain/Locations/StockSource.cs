namespace Inventory.Domain.Locations;

/// <summary>Who owns a location's quantity on hand (ADR-321).</summary>
public enum StockSource
{
    /// <summary>The platform: a person counts it by hand and fulfilment lowers it.</summary>
    Local,

    /// <summary>Another system, whose import sets it and no hand count; fulfilment still lowers it (ADR-321).</summary>
    External
}
