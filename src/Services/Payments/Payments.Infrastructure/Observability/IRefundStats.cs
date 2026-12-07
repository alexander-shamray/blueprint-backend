namespace Payments.Infrastructure.Observability;

/// <summary>The question <c>ReconciliationMetrics</c>' gauge asks of <c>payments.Refunds</c>.</summary>
public interface IRefundStats
{
    /// <summary>Refunds accepted for longer than <c>ReconciliationOptions.RefundOverdueAge</c>.</summary>
    int OverdueCount();
}
