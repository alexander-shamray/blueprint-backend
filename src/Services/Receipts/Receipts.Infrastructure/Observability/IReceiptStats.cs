namespace Receipts.Infrastructure.Observability;

/// <summary>The question <see cref="ReceiptMetrics"/>' gauge asks of the table.</summary>
public interface IReceiptStats
{
    /// <summary>Receipts still pending <c>FiscalOptions.OverdueAge</c> after they fell due.</summary>
    int OverdueCount();
}
