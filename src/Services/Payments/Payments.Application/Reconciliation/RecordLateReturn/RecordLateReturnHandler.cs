using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Orders;
using Payments.Domain.Intents;
using Payments.Domain.Orders;

namespace Payments.Application.Reconciliation.RecordLateReturn;

/// <summary>Ends the checks of a late payment under the order's lock, by what its return came to (ADR-255).</summary>
public sealed class RecordLateReturnHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
    TimeProvider clock,
    ILogger<RecordLateReturnHandler> log)
    : ICommandHandler<RecordLateReturnCommand, Result<string>>
{
    // §13.4's Information line for a business event, compiled once (CA1848, ADR-019); never the payer.
    private static readonly Action<ILogger, Guid, string, Exception?> Returned =
        LoggerMessage.Define<Guid, string>(
            LogLevel.Information,
            new EventId(1, nameof(Returned)),
            "The payment for cancelled order {OrderId} was returned at its provider as {Reference}.");

    // An error: the provider keeps money of an order nobody will fulfil, and only a person can move it now.
    private static readonly Action<ILogger, Guid, string, string, Exception?> Refused =
        LoggerMessage.Define<Guid, string, string>(
            LogLevel.Error,
            new EventId(2, nameof(Refused)),
            "The provider refused to return the payment for cancelled order {OrderId}, {Reference}: {Reason}.");

    public async Task<Result<string>> HandleAsync(RecordLateReturnCommand command, CancellationToken ct)
    {
        OrderId order = new(command.OrderId);

        // Held to commit, as every unit that moves the intent holds it (ADR-252).
        await orders.LockAsync(order, ct);

        if (await intents.GetAsync(order, ct) is not { OwesReturn: true } intent ||
            !string.Equals(intent.Reference, command.Reference, StringComparison.Ordinal))
        {
            return Result.Success(ReconciliationOutcomes.Stale);
        }

        if (command.Refusal is { } reason)
        {
            // A refusal is replayed under the refund's id, so asking again would only say it again.
            intent.StopChecking();
            Refused(log, command.OrderId, command.Reference, reason, null);
            return Result.Success(ReconciliationOutcomes.Unreturned);
        }

        intent.RecordReturnAfterCancellation(clock.GetUtcNow());
        Returned(log, command.OrderId, command.Reference, null);
        return Result.Success(ReconciliationOutcomes.Returned);
    }
}
