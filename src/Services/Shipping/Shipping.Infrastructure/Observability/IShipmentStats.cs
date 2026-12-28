namespace Shipping.Infrastructure.Observability;

/// <summary>The questions <see cref="ShipmentMetrics"/>' gauges ask of <c>shipping.Shipments</c>.</summary>
public interface IShipmentStats
{
    /// <summary>By state, a state with none left out.</summary>
    IReadOnlyDictionary<string, int> Waiting();

    /// <summary>Zero when the fulfilment claim would take nothing now.</summary>
    double FulfilmentOverdueSeconds();

    /// <summary>Zero when the tracking claim would take nothing now.</summary>
    double TrackingOverdueSeconds();

    /// <summary>Booked, unscanned rows past <c>ShipmentStats.FirstScanAge</c>, with no cancellation pending.</summary>
    int UnscannedCount();
}
