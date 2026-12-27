using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;

namespace Payments.Application.Refunds.AskSavedRefund;

/// <summary>Asks for the first of the order's saved refunds, the newest payment's, and records the answer.</summary>
/// <remarks>
/// Under the order's lock, so two deliveries ask for one refund in turn and the second finds it answered. A fault
/// leaves the row as it is, and the bus asks again under the same id for the same amount (ADR-406).
/// </remarks>
public sealed class AskSavedRefundHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
    IRefundRepository refunds,
    IPaymentChannels channels,
    TimeProvider clock,
    ILogger<AskSavedRefundHandler> log)
    : ICommandHandler<AskSavedRefundCommand, Result<AskedRefund?>>
{
    // An error: money taken off the order is not going back, which is for a person (ADR-258).
    private static readonly Action<ILogger, Guid, Guid, string, Exception?> NotReturned =
        LoggerMessage.Define<Guid, Guid, string>(
            LogLevel.Error,
            new EventId(1, nameof(NotReturned)),
            "Refund {RefundId} of what order {OrderId} no longer comes to was refused: {Reason}.");

    public async Task<Result<AskedRefund?>> HandleAsync(AskSavedRefundCommand command, CancellationToken ct)
    {
        OrderId order = new(command.OrderId);
        await orders.LockAsync(order, ct);

        foreach (PaymentIntent payment in (await intents.ListAsync(order, ct)).OrderByDescending(i => i.Sequence))
        {
            Refund? saved = (await refunds.ListAsync(payment.Id, ct))
                .FirstOrDefault(r => r.AwaitsAnswer && !command.Refused.Contains(r.Id.Value));

            if (saved is not null)
                return Result.Success<AskedRefund?>(await AskAsync(payment, saved, ct));
        }

        return Result.Success<AskedRefund?>(null);
    }

    private async Task<AskedRefund> AskAsync(PaymentIntent payment, Refund saved, CancellationToken ct)
    {
        RefundResult answer;

        try
        {
            answer = await channels.For(payment.Channel).RefundAsync(
                new RefundRequest(saved.Id.Value, saved.Reference, saved.Amount, saved.Currency, saved.Reason),
                ct);
        }
        catch (PaymentMismatchException ex)
        {
            // Not thrown yet, so the order's other refunds are asked for first; the row stays, holding its amount.
            return new AskedRefund(saved.Id.Value, ex.Message);
        }

        // Accepted is a row a notification or a check settles; declined is a failed one, and a review.
        RefundAnswers.Record(saved, answer, payment, clock.GetUtcNow());

        if (saved.Status == RefundStatus.Failed)
            NotReturned(log, saved.Id.Value, payment.Order.Value, saved.FailureReason!, null);

        return new AskedRefund(saved.Id.Value, null);
    }
}
