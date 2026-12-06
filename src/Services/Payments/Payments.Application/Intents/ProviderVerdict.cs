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
    public static string Apply(
        PaymentIntent intent,
        ReportedPayment reported,
        bool orderCancelled,
        DateTimeOffset now) =>
        (intent.Status, reported.Kind) switch
        {
            // A refund has no identity to settle yet, and its outcome is not the intent's.
            (_, ProviderNotification.RefundSucceeded or ProviderNotification.RefundFailed) =>
                NotificationOutcomes.Unapplied,

            // The cancellation raised the verdict (ADR-049); money reported after it is for a person.
            // Once: a notification and a reconciliation may each find the same money (ADR-252).
            (PaymentIntentStatus.Cancelled, ProviderNotification.Authorised or ProviderNotification.Captured)
                when intent.PaidAfterCancellationReportedAt is not null => NotificationOutcomes.Repeat,

            (PaymentIntentStatus.Cancelled, ProviderNotification.Authorised or ProviderNotification.Captured) =>
                intent.ReportPaidAfterCancellation(now) ? NotificationOutcomes.Late : NotificationOutcomes.Conflict,

            (PaymentIntentStatus.Cancelled, ProviderNotification.Declined) => NotificationOutcomes.Repeat,

            // ADR-245: the cancellation voided this authorisation, so a capture of it is money taken after the void.
            (PaymentIntentStatus.Authorised, ProviderNotification.Captured) when orderCancelled =>
                intent.ReportCapturedAfterVoid(now) ? NotificationOutcomes.Late : NotificationOutcomes.Conflict,

            // ADR-257: a capture this service did not record is still the fact, for no more than was held.
            (PaymentIntentStatus.Authorised, ProviderNotification.Captured) when !WithinHeld(intent, reported) =>
                NotificationOutcomes.Mismatch,

            (PaymentIntentStatus.Authorised, ProviderNotification.Captured) =>
                intent.Capture(PaymentAmounts.AtExponent(reported.Amount, intent.Currency), now)
                    ? NotificationOutcomes.Applied
                    : NotificationOutcomes.Conflict,

            // The capture already recorded, or the authorisation it took, told again.
            (PaymentIntentStatus.Captured, ProviderNotification.Captured or ProviderNotification.Authorised) =>
                NotificationOutcomes.Repeat,

            // No report records money taken in one step; only Start's answer does (ADR-246, ADR-257).
            (_, ProviderNotification.Captured) => NotificationOutcomes.Unapplied,

            (PaymentIntentStatus.Pending, ProviderNotification.Authorised) when !SameMoney(intent, reported) =>
                NotificationOutcomes.Mismatch,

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

    // More than was held is other money; less is a capture in part, which the provider may make (ADR-257).
    // Nothing taken is a capture only of a hold of nothing, which a zero total is.
    private static bool WithinHeld(PaymentIntent intent, ReportedPayment reported) =>
        string.Equals(intent.Currency, reported.Currency, StringComparison.Ordinal) &&
        PaymentAmounts.AtExponent(reported.Amount, intent.Currency) is var taken &&
        PaymentAmounts.AtExponent(intent.Amount, intent.Currency) is var held &&
        taken <= held &&
        (taken > 0m || (taken == 0m && held == 0m));

    // The currency first: an amount is rounded at its own currency's exponent, and the reported one may be unknown.
    private static bool SameMoney(PaymentIntent intent, ReportedPayment reported) =>
        string.Equals(intent.Currency, reported.Currency, StringComparison.Ordinal) &&
        PaymentAmounts.AtExponent(intent.Amount, intent.Currency) ==
        PaymentAmounts.AtExponent(reported.Amount, intent.Currency);
}
