using Common.Application;
using Exchange.Application.Journal;
using Exchange.Application.Neighbours;
using Exchange.Application.Sales;
using Exchange.Domain.Flows;

namespace Exchange.Application.Flows.RecordPage;

/// <summary>A page whose every record its owner has answered, so that its cursor moves with its refusals.</summary>
/// <param name="Holder">The cycle's lease; a page that outlived it moves nothing.</param>
/// <param name="Counted">What the figures say of the sales sent, on the last page of a stock read alone.</param>
public sealed record RecordPageCommand(
    Guid Holder,
    ImportTarget Target,
    FlowRead Read,
    FlowPace Pace,
    string Next,
    bool More,
    Guid? ReadId,
    IReadOnlyList<JournalEntry> Refused,
    IReadOnlyList<JournalKey> Accepted,
    IReadOnlyList<KnownProduct> Products,
    SalesCounted? Counted)
    : ICommand<Result>;
