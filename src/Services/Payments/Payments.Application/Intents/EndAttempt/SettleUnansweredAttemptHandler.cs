using Common.Application;
using Payments.Application.Orders;
using Payments.Domain.Intents;

namespace Payments.Application.Intents.EndAttempt;

/// <summary>Settles the end under the order's lock, so an answer to Start is seen here or finds the end said.</summary>
public sealed class SettleUnansweredAttemptHandler(
    IPaymentOrderStore orders,
    IPaymentIntentRepository intents,
    TimeProvider clock)
    : ICommandHandler<SettleUnansweredAttemptCommand, Result>
{
    public async Task<Result> HandleAsync(SettleUnansweredAttemptCommand command, CancellationToken ct)
    {
        PaymentOrderRecord? record = await orders.LockAsync(command.Payment.Order, ct);
        DateTimeOffset now = clock.GetUtcNow();

        if (record is not null &&
            record.NoStartInFlight(now) &&
            await intents.GetAsync(command.Payment, ct) is { IsEndedAttempt: true } intent)
        {
            // How it was undone stays unsaid: a voided payment does not tell whether it was ever held (ADR-241).
            if (command.Voided is { } voided)
                intent.RecordSettledReference(voided, now);
            else
                intent.SettleEndedAttempt(now);
        }

        return Result.Success();
    }
}
