using Payments.Domain.Intents;

namespace Payments.Application.Intents;

/// <summary>What keeps one attempt live at a time, whatever order a sender's messages come in (ADR-413).</summary>
internal static class PreviousAttempt
{
    /// <summary>Whether the attempt before this one was said to have ended; the first has none before it.</summary>
    public static async Task<bool> IsSettledAsync(
        IPaymentIntentRepository intents,
        PaymentIntentId payment,
        CancellationToken ct) =>
        payment.Attempt == 1 ||
        await intents.GetAsync(PaymentIntentId.First(payment.Order, payment.Attempt - 1), ct)
            is { IsSettledAttempt: true };
}
