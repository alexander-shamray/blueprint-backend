using Common.Application;
using Exchange.Application.Journal;
using Exchange.Application.Sales;
using Exchange.Domain.Flows;

namespace Exchange.Application.Flows.RecordPage;

/// <summary>Moves a flow's cursor and writes what became of its page's records, in one unit of work.</summary>
public sealed class RecordPageHandler(
    IImportLease lease,
    IImportFlowRepository flows,
    IImportJournal journal,
    ISaleLanes lanes,
    TimeProvider clock)
    : ICommandHandler<RecordPageCommand, Result>
{
    public async Task<Result> HandleAsync(RecordPageCommand command, CancellationToken ct)
    {
        if (!await lease.HoldAsync(command.Holder, ct))
            return Result.Failure(ExchangeErrors.LeaseLost);

        ImportTarget target = command.Target;
        ImportFlow flow = await flows.GetOrAddForUpdateAsync(target.Flow, target.Kind, target.LocationId, ct);
        DateTimeOffset now = clock.GetUtcNow();
        flow.Took(command.Read, command.Next, command.More, command.ReadId, now, command.Pace);

        // A key twice in a page is refused once at least, and that is what a person has to see.
        JournalEntry[] refused = [.. command.Refused.GroupBy(entry => entry.Key).Select(same => same.Last())];
        JournalKey[] accepted = [.. command.Accepted.Except(refused.Select(entry => entry.Key))];
        await journal.WriteAsync(target.Flow, refused, accepted, now, ct);
        await journal.KeepAsync(command.Products, ct);

        // Everything was presented, so a refusal that was not repeated is of a record the source no longer has.
        if (command.Read.Full && !command.More && flow.FullStartedAt is { } started)
            await journal.RemoveUnseenAsync(target.Flow, started, ct);

        if (command.Counted is { } counted && target.LocationId is { } location)
            await lanes.CountedAsync(location, counted, now, ct);

        return Result.Success();
    }
}
