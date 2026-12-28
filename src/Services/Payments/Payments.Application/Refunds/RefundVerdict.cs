using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Notifications;
using Payments.Domain.Refunds;

namespace Payments.Application.Refunds;

/// <summary>Applies a provider's word on one refund by the status it finds, and names what came of it.</summary>
/// <remarks>
/// ADR-258, as <c>ProviderVerdict</c> is ADR-241's: one place, so a notification and a reconciliation settle a
/// refund the same way. The caller holds the order's lock; the answer is one of <see cref="NotificationOutcomes"/>.
/// </remarks>
public static class RefundVerdict
{
    /// <summary>The reason recorded for a refund its provider took and later reported failed, with no code.</summary>
    public const string FailedLater = "refund_failed";

    /// <param name="held">Every refund of the intent, as read under the lock.</param>
    /// <param name="kind">One of <see cref="ProviderNotification"/>'s two refund kinds.</param>
    public static string Apply(
        PaymentIntent intent,
        IReadOnlyList<Refund> held,
        Guid? refundId,
        string kind,
        decimal amount,
        string currency,
        DateTimeOffset now)
    {
        // A refund made at the provider's console, or one whose unit never committed: not this service's yet.
        if (held.FirstOrDefault(r => r.Id.Value == refundId && r.Kind == RefundKind.Refund) is not { } refund)
            return NotificationOutcomes.Unapplied;

        if (!SameMoney(refund, amount, currency))
            return NotificationOutcomes.Mismatch;

        bool succeeded = kind == ProviderNotification.RefundSucceeded;

        if (refund.Status != RefundStatus.Accepted)
        {
            return (refund.Status == RefundStatus.Succeeded) == succeeded
                ? NotificationOutcomes.Repeat
                : NotificationOutcomes.Conflict;
        }

        return Settle(intent, held, refund, succeeded, now)
            ? NotificationOutcomes.Applied
            : NotificationOutcomes.Conflict;
    }

    /// <summary>Moves an accepted refund to what its provider says, and its intent where that ends something.</summary>
    /// <returns>Whether the refund moved; a settled one does not move again and raises nothing.</returns>
    public static bool Settle(
        PaymentIntent intent,
        IReadOnlyList<Refund> held,
        Refund refund,
        bool succeeded,
        DateTimeOffset now)
    {
        bool settled = succeeded
            ? refund.Succeed(intent.Channel, now, intent.EndedAttempt)
            : refund.Fail(FailedLater, now, intent.EndedAttempt);
        if (!settled)
            return false;

        // ADR-246's money is back: the one-step refund was the only thing the intent waited on.
        if (succeeded && refund.Id.Value == RefundIds.OneStep(intent.Id, intent.RefundIdKey))
            intent.RecordOneStepReturn();

        // The check was owed for the refunds alone; a pending or cancelled intent's is ADR-252's and stays.
        if (intent.Status is PaymentIntentStatus.Captured or PaymentIntentStatus.Unreturned &&
            !held.Any(r => r.Status == RefundStatus.Accepted))
        {
            intent.StopChecking();
        }

        return true;
    }

    // The currency first: an amount is rounded at its own currency's exponent, and the reported one may be unknown.
    public static bool SameMoney(Refund refund, decimal amount, string currency) =>
        string.Equals(refund.Currency, currency, StringComparison.Ordinal) &&
        PaymentAmounts.AtExponent(refund.Amount, refund.Currency) ==
        PaymentAmounts.AtExponent(amount, refund.Currency);
}
