using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Intents;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;

namespace Payments.Application.Orders.CloseSupplement;

/// <summary>Records that a supplement is no longer wanted, and ends it as a cancellation would (ADR-372).</summary>
/// <remarks>
/// Under the order's lock, so an authorisation sees the close or is ended by it (ADR-049). The order goes on, and
/// its other payments with it.
/// </remarks>
public sealed class CloseSupplementHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
    IRefundRepository refunds,
    IPaymentChannels channels,
    TimeProvider clock,
    ILogger<CloseSupplementHandler> log)
    : ICommandHandler<CloseSupplementCommand, Result>
{
    public async Task<Result> HandleAsync(CloseSupplementCommand command, CancellationToken ct)
    {
        PaymentIntentId payment = new(new OrderId(command.OrderId), command.Sequence);

        await orders.LockAsync(payment.Order, ct);
        await orders.CloseSupplementAsync(payment, command.ClosedAt, ct);

        if (await intents.GetAsync(payment, ct) is { } intent)
        {
            await PaymentEnding.EndAsync(
                intent, DeclineReasons.ProposalClosed, refunds, channels, clock.GetUtcNow(), log, ct);
        }

        return Result.Success();
    }
}
