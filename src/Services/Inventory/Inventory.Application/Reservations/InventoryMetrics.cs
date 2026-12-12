using System.Diagnostics.Metrics;

namespace Inventory.Application.Reservations;

/// <summary>§13.3's business-shaped counters, each fired by the projection claiming its row, not a handler.</summary>
public sealed class InventoryMetrics
{
    private readonly Counter<long> _unreserved;
    private readonly Counter<long> _shortfalls;
    private readonly Counter<long> _importShortfalls;

    public InventoryMetrics(IMeterFactory factory)
    {
        Meter meter = factory.Create("Inventory.Reservations");
        _unreserved = meter.CreateCounter<long>(
            "inventory.fulfilment.unreserved",
            unit: "{reservation}",
            description: "Despatches that met a reservation already released (ADR-029's open case).");
        _shortfalls = meter.CreateCounter<long>(
            "inventory.amendment.shortfall",
            unit: "{line}",
            description: "Amended lines packed beyond what their location had free (ADR-320).");
        _importShortfalls = meter.CreateCounter<long>(
            "inventory.import.shortfall",
            unit: "{product}",
            description: "Products an import left a location selling less of than it had committed (ADR-332).");
    }

    public void UnreservedDespatch() => _unreserved.Add(1);

    public void Shortfall() => _shortfalls.Add(1);

    public void ImportShortfall() => _importShortfalls.Add(1);
}
