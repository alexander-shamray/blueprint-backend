using Common.Application;
using Payments.Application.Provider;
using Payments.Application.Reconciliation;
using Payments.Application.Reconciliation.ApplyProviderStatus;
using Payments.Domain.Intents;
using Payments.Domain.Orders;

namespace Payments.Application.Intents.EndAttempt;

/// <summary>Asks the provider with no transaction open whether the attempt was paid, and ends it if not.</summary>
/// <remarks>
/// Pending says only that no news came, so the provider is asked before anything is voided. It holds no repository,
/// as ADR-235's <c>StartPaymentHandler</c> holds none: each unit reads the intent again under the order's lock.
/// </remarks>
public sealed class EndPaymentAttemptHandler(IDispatcher dispatcher, IPaymentChannels channels)
    : ICommandHandler<EndPaymentAttemptCommand, Result>
{
    public async Task<Result> HandleAsync(EndPaymentAttemptCommand command, CancellationToken ct)
    {
        PaymentIntentId payment = PaymentIntentId.First(new OrderId(command.OrderId), command.Attempt);

        Result<AttemptStep> step = await dispatcher.SendAsync(
            new SettleAttemptCommand(payment, AttemptReading.None),
            ct);

        if (step.IsFailure || step.Value is not { Channel: { } channel, Reference: { } reference })
            return step;

        ProviderPayment? answer = await channels.For(channel).GetAsync(reference, ct);

        // A payment read as voided holds nothing, and the void may be this command's own, its unit lost before the
        // commit. Applied, it would be a decline, and the order would be cancelled for it.
        if (answer is { Status: ProviderPayment.Voided })
            return await dispatcher.SendAsync(new SettleAttemptCommand(payment, AttemptReading.Voided), ct);

        Result<string> applied = await dispatcher.SendAsync(
            new ApplyProviderStatusCommand(payment, reference, answer, Closing: false),
            ct);

        if (applied.IsFailure)
            return applied;

        // Money already taken is no void's to return, so the end is not said and a person decides.
        if (answer is { Status: ProviderPayment.Captured } && applied.Value == ReconciliationOutcomes.Mismatch)
        {
            throw new PaymentMismatchException(
                $"The {channel} channel took another amount for {payment} as {reference} than it was opened for.");
        }

        return await dispatcher.SendAsync(new SettleAttemptCommand(payment, AttemptReading.Unpaid), ct);
    }
}
