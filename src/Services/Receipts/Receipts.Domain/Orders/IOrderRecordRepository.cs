using Receipts.Domain.Documents;

namespace Receipts.Domain.Orders;

public interface IOrderRecordRepository
{
    /// <summary>
    /// Loads the record, or adds an empty one, under a lock held to the end of the unit of work, on the row or on
    /// its absent key: the four events that fill it arrive in any order, two at once.
    /// </summary>
    Task<OrderRecord> GetOrAddForUpdateAsync(OrderId id, CancellationToken ct);

    /// <summary>Keeps the receipts the record has just made due, in its own unit of work.</summary>
    void AddReceipts(IReadOnlyList<Receipt> due);

    /// <summary>A pending receipt still held under <paramref name="lease"/>, locked to the end of the unit of work,
    /// or null where it has ended or a later pass took it.</summary>
    Task<LeasedReceipt?> GetLeasedAsync(ReceiptId id, DateTimeOffset lease, CancellationToken ct);
}
