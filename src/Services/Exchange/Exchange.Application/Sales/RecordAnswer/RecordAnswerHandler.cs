using Common.Application;
using Exchange.Domain.Sales;

namespace Exchange.Application.Sales.RecordAnswer;

public sealed class RecordAnswerHandler(ISaleOrderRepository orders, ISaleLanes lanes, TimeProvider clock)
    : ICommandHandler<RecordAnswerCommand, Result>
{
    public async Task<Result> HandleAsync(RecordAnswerCommand command, CancellationToken ct)
    {
        // The order before its location, as every writer takes the two.
        if (await orders.FindByDocumentForUpdateAsync(command.Document, ct) is not { } order)
            return Result.Failure(SaleErrors.DocumentNotFound);

        if (!await lanes.EndTurnAsync(command.LocationId, command.Lease, ct))
            return Result.Failure(SaleErrors.TurnLost);

        if (command.StatusAt is { } at)
            order.StatusAnswered(command.Document, at, command.Refusal);
        else
            order.Answered(command.Document, command.Refusal, clock.GetUtcNow());

        return Result.Success();
    }
}
