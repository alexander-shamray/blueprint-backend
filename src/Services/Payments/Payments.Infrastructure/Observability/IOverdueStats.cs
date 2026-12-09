namespace Payments.Infrastructure.Observability;

/// <summary>The questions <c>ReconciliationMetrics</c>' two gauges ask of the tables.</summary>
public interface IOverdueStats
{
    /// <summary>Refunds accepted for longer than <c>ReconciliationOptions.RefundOverdueAge</c>.</summary>
    int RefundCount();

    /// <summary>Payments due on delivery and unreported <c>ReconciliationOptions.CollectionOverdueAge</c> on.</summary>
    int CollectionCount();
}
