using Common.Application;
using Exchange.Domain.Flows;

namespace Exchange.Application.Flows.RecordFailure;

public sealed class RecordFailureHandler(IImportLease lease, IImportFlowRepository flows, TimeProvider clock)
    : ICommandHandler<RecordFailureCommand, Result>
{
    public async Task<Result> HandleAsync(RecordFailureCommand command, CancellationToken ct)
    {
        if (!await lease.HoldAsync(command.Holder, ct))
            return Result.Failure(ExchangeErrors.LeaseLost);

        ImportTarget target = command.Target;
        ImportFlow flow = await flows.GetOrAddForUpdateAsync(target.Flow, target.Kind, target.LocationId, ct);
        flow.Failed(clock.GetUtcNow(), command.Pace, command.CursorLost);

        return Result.Success();
    }
}
