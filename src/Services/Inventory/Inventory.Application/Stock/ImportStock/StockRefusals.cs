using Common.Domain;
using Inventory.Domain.Stock;

namespace Inventory.Application.Stock.ImportStock;

/// <summary>Why one record of an import is refused alone, as the code its sender journals (ADR-332).</summary>
public static class StockRefusals
{
    public const string QuantityNegative = "stock.quantity_negative";
    public const string QuantityTooFine = "stock.quantity_too_fine";
    public const string QuantityTooLarge = "stock.quantity_too_large";
    public const string BatchCodeTooLong = "stock.batch_code_too_long";
    public const string SellablePastExpiry = "stock.sellable_past_expiry";

    /// <summary>The code, or null for a record the ledger can hold.</summary>
    public static string? Of(string batchCode, decimal onHand, DateTimeOffset? expiry, DateTimeOffset? sellableUntil)
    {
        if (onHand < 0)
            return QuantityNegative;
        if (onHand > StockBatch.MaxOnHand)
            return QuantityTooLarge;
        // The column would round a finer one without a word (ADR-282).
        if (decimal.Round(onHand, UnitsOfMeasure.MaxDecimalPlaces) != onHand)
            return QuantityTooFine;
        if (batchCode.Length > StockBatch.MaxBatchCodeLength)
            return BatchCodeTooLong;

        // Only sellable-until is compared with the clock, so one absent or later would sell goods past their expiry.
        return expiry is not null && (sellableUntil is null || sellableUntil > expiry) ? SellablePastExpiry : null;
    }
}
