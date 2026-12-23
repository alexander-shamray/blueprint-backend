using Exchange.Application.Journal;
using Exchange.Application.Neighbours;

namespace Exchange.Infrastructure.Import;

/// <summary>A page its owner has answered, record by record.</summary>
/// <param name="Unchanged">How many of the accepted moved nothing.</param>
internal sealed record HandedPage(
    string Next,
    bool More,
    Guid? ReadId,
    IReadOnlyList<JournalEntry> Refused,
    IReadOnlyList<JournalKey> Accepted,
    IReadOnlyList<KnownProduct> Products,
    int Unchanged);
