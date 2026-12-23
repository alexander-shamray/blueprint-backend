using Exchange.Application.Neighbours;
using Exchange.Domain.Flows;

namespace Exchange.Application.Journal;

/// <summary>The open refusals and the map of known products, both written inside the page's unit of work.</summary>
public interface IImportJournal
{
    /// <summary>Opens or repeats each refusal, and removes each open one whose record was accepted.</summary>
    Task WriteAsync(
        FlowKey flow,
        IReadOnlyList<JournalEntry> refused,
        IReadOnlyList<JournalKey> accepted,
        DateTimeOffset now,
        CancellationToken ct);

    /// <summary>Removes each refusal a read of everything did not repeat.</summary>
    Task RemoveUnseenAsync(FlowKey flow, DateTimeOffset since, CancellationToken ct);

    Task KeepAsync(IReadOnlyList<KnownProduct> products, CancellationToken ct);
}
