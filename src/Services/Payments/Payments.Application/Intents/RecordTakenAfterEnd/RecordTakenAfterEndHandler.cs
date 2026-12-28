using Common.Application;
using Microsoft.Extensions.Logging;
using Payments.Application.Orders;
using Payments.Domain.Intents;

namespace Payments.Application.Intents.RecordTakenAfterEnd;

/// <summary>Keeps the reference and owes the money back, under the order's lock (ADR-417).</summary>
public sealed class RecordTakenAfterEndHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
    TimeProvider clock,
    ILogger<RecordTakenAfterEndHandler> log)
    : ICommandHandler<RecordTakenAfterEndCommand, Result<bool>>
{
    // An error, as any late payment found by a check is: a provider holds money nobody wants (§13.4).
    private static readonly Action<ILogger, Guid, string, Exception?> Taken =
        LoggerMessage.Define<Guid, string>(
            LogLevel.Error,
            new EventId(1, nameof(Taken)),
            "The ended payment for order {OrderId} was found taken as {Reference}, which had never been recorded.");

    public async Task<Result<bool>> HandleAsync(RecordTakenAfterEndCommand command, CancellationToken ct)
    {
        // Held to commit, so an answer to Start still on its way finds the reference recorded and undoes nothing.
        await orders.LockAsync(command.Payment.Order, ct);

        bool recorded = await intents.GetAsync(command.Payment, ct) is { } intent &&
            intent.FindTakenAfterCancellation(command.Reference, clock.GetUtcNow());

        if (recorded)
            Taken(log, command.Payment.Order.Value, command.Reference, null);

        return Result.Success(recorded);
    }
}
