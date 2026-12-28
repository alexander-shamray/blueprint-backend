using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Orders;
using Payments.Application.Provider;
using Payments.Application.Refunds;
using Payments.Domain.Intents;
using Payments.Domain.Refunds;

namespace Payments.Application.Reconciliation.RecordLateReturn;

/// <summary>Records what a late payment's return came to, under the order's lock (ADR-255).</summary>
/// <remarks>
/// ADR-258: a refund it made is a row of the order's, settled here as the provider's read has it. ADR-261: only
/// the money's return ends the checks.
/// </remarks>
public sealed class RecordLateReturnHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
    IRefundRepository refunds,
    TimeProvider clock,
    ILogger<RecordLateReturnHandler> log)
    : ICommandHandler<RecordLateReturnCommand, Result<string>>
{
    // §13.4's Information line for a business event, compiled once (CA1848, ADR-019); never the payer.
    private static readonly Action<ILogger, Guid, string, Exception?> Returned =
        LoggerMessage.Define<Guid, string>(
            LogLevel.Information,
            new EventId(1, nameof(Returned)),
            "The ended payment for order {OrderId} was returned at its provider as {Reference}.");

    // An error: the provider keeps money of a payment nobody wants, and only a person can move it now.
    private static readonly Action<ILogger, Guid, string, string, Exception?> Refused =
        LoggerMessage.Define<Guid, string, string>(
            LogLevel.Error,
            new EventId(2, nameof(Refused)),
            "The ended payment for order {OrderId}, {Reference}, was not returned in full: {Reason}.");

    public async Task<Result<string>> HandleAsync(RecordLateReturnCommand command, CancellationToken ct)
    {
        Guid order = command.Payment.Order.Value;

        // Held to commit, as every unit that moves the intent holds it (ADR-252).
        await orders.LockAsync(command.Payment.Order, ct);

        if (await intents.GetAsync(command.Payment, ct) is not { OwesReturn: true } intent ||
            !string.Equals(intent.Reference, command.Reference, StringComparison.Ordinal))
        {
            return Result.Success(ReconciliationOutcomes.Stale);
        }

        DateTimeOffset now = clock.GetUtcNow();

        if (command.Refund is { } late)
            await RecordAsync(intent, command.Reference, late, command.Refusal, now, ct);

        if (command.InFlight)
            return Result.Success(ReconciliationOutcomes.Returning);

        if (command.Refusal is { } reason)
        {
            // ADR-261: the check stays owed, so the outcome is counted again until the provider shows the money back.
            Refused(log, order, command.Reference, reason, null);
            return Result.Success(ReconciliationOutcomes.Unreturned);
        }

        intent.RecordReturnAfterCancellation(now);
        Returned(log, order, command.Reference, null);
        return Result.Success(ReconciliationOutcomes.Returned);
    }

    /// <summary>Writes the late refund's row the first time it is seen, and settles it once and no more.</summary>
    private async Task RecordAsync(
        PaymentIntent intent,
        string reference,
        LateRefund late,
        string? refusal,
        DateTimeOffset now,
        CancellationToken ct)
    {
        RefundId id = new(RefundIds.Late(intent.Id, intent.RefundIdKey));
        Refund? refund = (await refunds.ListAsync(intent.Id, ct)).FirstOrDefault(r => r.Id == id);

        if (refund is null)
        {
            refund = Refund.Requested(
                id,
                intent.Id,
                reference,
                late.Amount,
                late.Currency,
                DeclineReasons.Ending(intent.Id, intent.DeclineReason),
                now);
            refunds.Add(refund);
        }

        // Guarded by the row's status: a notification may have settled it first, and one event is raised.
        if (late.Status == ProviderRefund.Succeeded)
            refund.Succeed(intent.Channel, now, intent.EndedAttempt);
        else if (late.Status == ProviderRefund.Failed)
            refund.Fail(refusal ?? RefundVerdict.FailedLater, now, intent.EndedAttempt);
    }
}
