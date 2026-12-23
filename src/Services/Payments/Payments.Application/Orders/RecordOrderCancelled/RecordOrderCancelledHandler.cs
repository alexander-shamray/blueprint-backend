using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Intents;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;

namespace Payments.Application.Orders.RecordOrderCancelled;

/// <summary>Records the cancellation, and ends, voids or refunds a payment of the order (§3.2, §9.6).</summary>
/// <remarks>
/// The stamp goes first and holds its lock to commit, so an <c>AuthorisePayment</c> for the order sees it or is
/// voided by it (ADR-049), and a capture sees it or is refunded by it (ADR-257).
/// </remarks>
public sealed class RecordOrderCancelledHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
    IRefundRepository refunds,
    IPaymentChannels channels,
    TimeProvider clock,
    ILogger<RecordOrderCancelledHandler> log)
    : ICommandHandler<RecordOrderCancelledCommand, Result<IReadOnlyList<int>>>
{
    public async Task<Result<IReadOnlyList<int>>> HandleAsync(
        RecordOrderCancelledCommand command,
        CancellationToken ct)
    {
        OrderId order = new(command.OrderId);

        await orders.RecordCancelledAsync(order, command.CancelledAt, ct);

        IReadOnlyList<PaymentIntent> payments = await intents.ListAsync(order, ct);

        if (payments.FirstOrDefault(i => i.Sequence == command.Sequence) is { } payment)
        {
            await PaymentEnding.EndAsync(
                payment, DeclineReasons.OrderCancelled, refunds, channels, clock.GetUtcNow(), log, ct);
        }

        return Result.Success<IReadOnlyList<int>>(
            [.. payments.Where(i => i.Id.IsSupplement).Select(i => i.Sequence)]);
    }
}
