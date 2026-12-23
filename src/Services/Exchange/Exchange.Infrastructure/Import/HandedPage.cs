using Exchange.Application.Journal;
using Exchange.Application.Neighbours;
using Exchange.Application.Sales;

namespace Exchange.Infrastructure.Import;

/// <summary>A page its owner has answered, record by record.</summary>
/// <param name="Unchanged">How many of the accepted moved nothing.</param>
/// <param name="Counted">What a stock read's last page says of the sales sent, and null on every other.</param>
internal sealed record HandedPage(
    string Next,
    bool More,
    Guid? ReadId,
    IReadOnlyList<JournalEntry> Refused,
    IReadOnlyList<JournalKey> Accepted,
    IReadOnlyList<KnownProduct> Products,
    int Unchanged,
    SalesCounted? Counted = null);
