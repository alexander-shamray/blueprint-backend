using Common.Application;
using Receipts.Domain.Orders;

namespace Receipts.Application.Fiscal.RecordReceiptOutcome;

/// <summary>Ends a receipt, through the order it is for (ADR-357).</summary>
public sealed class RecordReceiptOutcomeHandler(IOrderRecordRepository orders, TimeProvider clock)
    : ICommandHandler<RecordReceiptOutcomeCommand, Result>
{
    public async Task<Result> HandleAsync(RecordReceiptOutcomeCommand command, CancellationToken ct)
    {
        if (await orders.GetLeasedAsync(command.ReceiptId, command.Lease, ct) is not { } leased)
            return Result.Failure(ReceiptErrors.NotLeased);

        DateTimeOffset now = clock.GetUtcNow();

        switch (command.Answer)
        {
            case FiscalAnswer.Issued issued:
                leased.Order.Issue(leased.Receipt, issued.Record, now);
                break;
            case FiscalAnswer.Refused refused:
                leased.Order.Refuse(leased.Receipt, refused.Reason, now);
                break;
            default:
                leased.Order.Abandon(leased.Receipt, now);
                break;
        }

        return Result.Success();
    }
}
