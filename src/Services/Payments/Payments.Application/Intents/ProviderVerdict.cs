using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Notifications;

namespace Payments.Application.Intents;

/// <summary>What a provider says became of a payment, in a notification's terms, whoever asked or was told.</summary>
/// <param name="Kind">One of <see cref="ProviderNotification"/>'s kinds.</param>
public readonly record struct ReportedPayment(string Kind, decimal Amount, string Currency, string? Reason);

/// <summary>Applies a provider's word to an intent by the status it finds, and names what came of it.</summary>
/// <remarks>
/// ADR-241's table, in one place so a notification and a reconciliation cannot read one report two ways (ADR-252).
/// The caller holds the order's lock; the answer is one of <see cref="NotificationOutcomes"/>.
/// </remarks>
public static class ProviderVerdict
{
    /// <param name="ended">The payment is no longer wanted: its order was cancelled, or its proposal closed (ADR-372).
    /// </param>
    /// <param name="share">Its part of the order's total, as amended (ADR-322, ADR-372); null with no record.</param>
    public static string Apply(
        PaymentIntent intent,
        ReportedPayment reported,
        bool ended,
        decimal? share,
        DateTimeOffset now) =>
        (intent.Status, reported.Kind) switch
        {
            // A refund's outcome is its own row's and not the intent's: RefundVerdict settles it (ADR-258).
            (_, ProviderNotification.RefundSucceeded or ProviderNotification.RefundFailed) =>
                NotificationOutcomes.Unapplied,

            // The cancellation raised the verdict (ADR-049); money reported after it is for a person.
            // Once: a notification and a reconciliation may each find the same money (ADR-252).
            (PaymentIntentStatus.Cancelled, ProviderNotification.Authorised or ProviderNotification.Captured)
                when intent.PaidAfterCancellationReportedAt is not null => NotificationOutcomes.Repeat,

            // ADR-241: the hold or the money Start answered with, told late, was given back when that answer came.
            (PaymentIntentStatus.Cancelled, ProviderNotification.Authorised) when intent.UndoneStart is not null =>
                NotificationOutcomes.Repeat,

            (PaymentIntentStatus.Cancelled, ProviderNotification.Captured)
                when intent.UndoneStart == UndoneStart.Refunded && WithinHeld(intent, reported) =>
                NotificationOutcomes.Repeat,

            (PaymentIntentStatus.Cancelled, ProviderNotification.Authorised or ProviderNotification.Captured) =>
                intent.ReportPaidAfterCancellation(now) ? NotificationOutcomes.Late : NotificationOutcomes.Conflict,

            (PaymentIntentStatus.Cancelled, ProviderNotification.Declined) => NotificationOutcomes.Repeat,

            // ADR-245: the cancellation voided this authorisation, so a capture of it is money taken after the void.
            (PaymentIntentStatus.Authorised, ProviderNotification.Captured) when ended =>
                intent.ReportCapturedAfterVoid(now) ? NotificationOutcomes.Late : NotificationOutcomes.Conflict,

            // ADR-257: a capture this service did not record is still the fact, for no more than was held.
            (PaymentIntentStatus.Authorised, ProviderNotification.Captured) when !WithinHeld(intent, reported) =>
                NotificationOutcomes.Mismatch,

            (PaymentIntentStatus.Authorised, ProviderNotification.Captured) =>
                intent.Capture(PaymentAmounts.AtExponent(reported.Amount, intent.Currency), now)
                    ? NotificationOutcomes.Applied
                    : NotificationOutcomes.Conflict,

            // ADR-271: the report is the only word on money collected on delivery, for no more than was opened.
            (PaymentIntentStatus.OnDelivery, ProviderNotification.Captured)
                when !Collectable(intent, reported, Due(intent, share)) => NotificationOutcomes.Mismatch,

            (PaymentIntentStatus.OnDelivery, ProviderNotification.Captured) =>
                intent.Collect(
                    PaymentAmounts.AtExponent(reported.Amount, intent.Currency),
                    Due(intent, share),
                    ended,
                    now)
                    ? ended ? NotificationOutcomes.Late : NotificationOutcomes.Applied
                    : NotificationOutcomes.Conflict,

            // Nothing was owed for a cancelled order, and a second refusal is the first one told again.
            (PaymentIntentStatus.OnDelivery, ProviderNotification.Declined) =>
                !ended &&
                intent.RecordCaptureFailure(reported.Reason ?? DeclineReasons.RefusedOnDelivery, now)
                    ? NotificationOutcomes.Applied
                    : NotificationOutcomes.Repeat,

            // The capture already recorded, or the authorisation it took, told again.
            (PaymentIntentStatus.Captured, ProviderNotification.Captured or ProviderNotification.Authorised) =>
                NotificationOutcomes.Repeat,

            // ADR-246: the money is already with a person, and the report says nothing they do not know.
            (PaymentIntentStatus.Unreturned, ProviderNotification.Captured) => NotificationOutcomes.Unapplied,

            (PaymentIntentStatus.Pending, ProviderNotification.Authorised or ProviderNotification.Captured)
                when !SameMoney(intent, reported) => NotificationOutcomes.Mismatch,

            // ADR-387: a channel that charges in one step reports the capture alone, which is the verdict too.
            (PaymentIntentStatus.Pending, ProviderNotification.Captured) =>
                intent.TakeInOneStep(intent.Reference!, now)
                    ? NotificationOutcomes.Applied
                    : NotificationOutcomes.Conflict,

            (PaymentIntentStatus.Pending, ProviderNotification.Authorised) =>
                intent.Authorise(intent.Reference!, now)
                    ? NotificationOutcomes.Applied
                    : NotificationOutcomes.Conflict,

            (PaymentIntentStatus.Pending, ProviderNotification.Declined) =>
                intent.Decline(reported.Reason ?? DeclineReasons.DeclinedByProvider, now)
                    ? NotificationOutcomes.Applied
                    : NotificationOutcomes.Conflict,

            (PaymentIntentStatus.Authorised, ProviderNotification.Authorised) => NotificationOutcomes.Repeat,
            (PaymentIntentStatus.Declined, ProviderNotification.Declined) => NotificationOutcomes.Repeat,

            _ => NotificationOutcomes.Conflict
        };

    // More than was held is other money; less is a capture in part, down to nothing, as CapturePayment may ask.
    private static bool WithinHeld(PaymentIntent intent, ReportedPayment reported) =>
        string.Equals(intent.Currency, reported.Currency, StringComparison.Ordinal) &&
        PaymentAmounts.AtExponent(reported.Amount, intent.Currency) is var taken &&
        taken >= 0m &&
        taken <= PaymentAmounts.AtExponent(intent.Amount, intent.Currency);

    // A collection of nothing is a refusal, which is reported as a decline and leaves the payment collectable.
    private static bool Collectable(PaymentIntent intent, ReportedPayment reported, decimal due) =>
        WithinHeld(intent, reported) && (PaymentAmounts.AtExponent(reported.Amount, intent.Currency) > 0m || due == 0m);

    // ADR-323: the share of the amended total, as a despatch capture takes it, within what the payment was opened for.
    private static decimal Due(PaymentIntent intent, decimal? share) =>
        share is { } total
            ? Math.Min(Math.Max(PaymentAmounts.AtExponent(total, intent.Currency), 0m), intent.Amount)
            : intent.Amount;

    // The currency first: an amount is rounded at its own currency's exponent, and the reported one may be unknown.
    private static bool SameMoney(PaymentIntent intent, ReportedPayment reported) =>
        string.Equals(intent.Currency, reported.Currency, StringComparison.Ordinal) &&
        PaymentAmounts.AtExponent(intent.Amount, intent.Currency) ==
        PaymentAmounts.AtExponent(reported.Amount, intent.Currency);
}
