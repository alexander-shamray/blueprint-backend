using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;

namespace Payments.Application.Refunds.RefundPayment;

/// <summary>Refunds a captured payment under the order's lock, by what is still refundable (ADR-258).</summary>
/// <remarks>
/// Called inside the unit, as a capture is (ADR-257, ADR-070): <see cref="RefundRequest"/>'s key makes a retried
/// unit a replay. A fault is no decline: it leaves the handler and the bus redelivers (ADR-247).
/// </remarks>
public sealed class RefundPaymentHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
    IRefundRepository refunds,
    IPaymentChannels channels,
    TimeProvider clock,
    ILogger<RefundPaymentHandler> log)
    : ICommandHandler<RefundPaymentCommand, Result>
{
    // §13.4's Information line for a business event, compiled once (CA1848, ADR-019); never the payer.
    private static readonly Action<ILogger, Guid, Guid, Guid?, RefundStatus, Exception?> Asked =
        LoggerMessage.Define<Guid, Guid, Guid?, RefundStatus>(
            LogLevel.Information,
            new EventId(1, nameof(Asked)),
            "Refund {RefundId} of the payment for order {OrderId}, asked for by {RequestedBy}, is {Status}.");

    // An error: money someone decided to return is not going back, which is for a person (ADR-258).
    private static readonly Action<ILogger, Guid, Guid, Guid?, string, Exception?> Refused =
        LoggerMessage.Define<Guid, Guid, Guid?, string>(
            LogLevel.Error,
            new EventId(2, nameof(Refused)),
            "Refund {RefundId} of the payment for order {OrderId}, asked for by {RequestedBy}, was refused: {Reason}.");

    public async Task<Result> HandleAsync(RefundPaymentCommand command, CancellationToken ct)
    {
        OrderId order = new(command.OrderId);
        PaymentIntentId named = new(order, command.Sequence);
        RefundId id = new(command.RefundId);

        // First, and held to commit, so a second refund, a cancellation and a report each see what this left.
        PaymentOrderRecord? record = await orders.LockAsync(order, ct);
        PaymentIntentId payment = record?.Current(named) ?? named;

        PaymentIntent? intent = await intents.GetAsync(payment, ct);
        IReadOnlyList<Refund> held = await refunds.ListAsync(payment, ct);

        // The id is the key: the same refund asked again changes nothing, whatever became of the first.
        if ((held.FirstOrDefault(r => r.Id == id) ?? await refunds.GetAsync(id, ct)) is { } known)
            return IsSame(known, payment, command) ? Result.Success() : Result.Failure(RefundErrors.IdInUse);

        // An id this service works out for a payment's own refund or void is no caller's to take (ADR-258); an
        // amendment's is keyed by a secret no caller holds (ADR-325).
        foreach (Guid reserving in RefundRequest.OrdersReserving(id.Value))
        {
            if (reserving == order.Value ||
                await intents.GetAsync(PaymentIntentId.First(new OrderId(reserving)), ct) is not null)
                return Result.Failure(RefundErrors.IdInUse);
        }

        if (intent is not { Status: PaymentIntentStatus.Captured, Reference: { } reference, CapturedAmount: { } taken })
            return Result.Failure(RefundErrors.NothingCaptured);

        if (!string.Equals(command.Currency, intent.Currency, StringComparison.Ordinal))
            return Result.Failure(RefundErrors.CurrencyMismatch);

        decimal amount = PaymentAmounts.AtExponent(command.Amount, intent.Currency);

        if (amount > Refund.Refundable(intent, held))
            return Result.Failure(RefundErrors.AboveRefundable);

        IPaymentProvider provider = channels.For(intent.Channel);

        // Asked only for a part, so a refund of everything taken costs one call.
        if (amount < taken && !(await provider.CapabilitiesAsync(ct)).PartialRefund)
            return Result.Failure(RefundErrors.PartialUnsupported);

        DateTimeOffset now = clock.GetUtcNow();

        // Built before the call, so an amount or a reason the domain refuses reaches no provider.
        Refund refund = Refund.Requested(
            id,
            payment,
            reference,
            amount,
            intent.Currency,
            command.Reason,
            now,
            command.Lines,
            requestedBy: command.RequestedBy);

        RefundResult answer = await provider.RefundAsync(
            new RefundRequest(id.Value, reference, amount, intent.Currency, command.Reason),
            ct);

        refunds.Add(refund);
        RefundAnswers.Record(refund, answer, intent, now);

        if (refund.Status == RefundStatus.Failed)
            Refused(log, id.Value, order.Value, refund.RequestedBy, refund.FailureReason!, null);
        else
            Asked(log, id.Value, order.Value, refund.RequestedBy, refund.Status, null);

        return Result.Success();
    }

    // The money and its lines, not the reason: a sender that words the reason anew has not asked for another refund,
    // and one that names other lines would take a success for a receipt that states them (ADR-361).
    private static bool IsSame(Refund known, PaymentIntentId payment, RefundPaymentCommand command) =>
        known.Payment == payment &&
        known.Kind == RefundKind.Refund &&
        string.Equals(known.Currency, command.Currency, StringComparison.Ordinal) &&
        PaymentAmounts.AtExponent(known.Amount, known.Currency) ==
        PaymentAmounts.AtExponent(command.Amount, known.Currency) &&
        known.Lines.ToHashSet().SetEquals(command.Lines ?? []);
}
