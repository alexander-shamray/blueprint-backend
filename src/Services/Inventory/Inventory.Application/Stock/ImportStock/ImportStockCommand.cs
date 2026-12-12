using Common.Application;

namespace Inventory.Application.Stock.ImportStock;

/// <summary>One page of one location's figures, read from the system that counts it (ADR-332).</summary>
/// <param name="Kind">An <see cref="ImportKind"/>'s name.</param>
/// <param name="ReadId">The read this page belongs to; a snapshot's rows are stamped with it.</param>
/// <param name="SettledOrderIds">Orders whose sale these figures count; on the final page only, as is AsOf.</param>
public sealed record ImportStockCommand(
    Guid LocationId,
    string? Kind,
    Guid ReadId,
    bool? Last,
    IReadOnlyList<StockRecord>? Records,
    IReadOnlyList<Guid>? SettledOrderIds = null,
    DateTimeOffset? AsOf = null)
    : ICommand<Result<ImportStockResult>>
{
    public const int MaxRecords = 1000;

    /// <summary>What is over it waits for the next read, its goods staying committed until then.</summary>
    public const int MaxSettledOrders = 1000;
}

/// <param name="BatchCode">Absent or empty for stock that has no batch.</param>
/// <param name="OnHand">Nullable, so an omitted quantity is a 400 rather than a batch set to nothing.</param>
/// <param name="SellableUntil">The expiry less the product's margin, worked out by the sender (ADR-332).</param>
public sealed record StockRecord(
    Guid ProductId,
    string? BatchCode,
    decimal? OnHand,
    DateTimeOffset? Expiry = null,
    DateTimeOffset? SellableUntil = null);

/// <param name="Refused">Every record that was not applied; the rest were.</param>
public sealed record ImportStockResult(IReadOnlyList<RefusedStockRecord> Refused);

/// <param name="Reason">A <see cref="StockRefusals"/> code.</param>
public sealed record RefusedStockRecord(Guid ProductId, string BatchCode, string Reason);
