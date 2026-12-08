using Common.Application;

namespace Payments.Application.Intents.TakeCapture;

/// <summary>The stable codes a capture is refused with before any call is made (ADR-257).</summary>
public static class CaptureErrors
{
    /// <summary>The reason of this service's own: the order's cancellation released the authorisation.</summary>
    public const string AuthorisationVoided = "authorisation_voided";

    public static readonly Error NoAuthorisation = Error.Rule(
        "payment.capture.no_authorisation",
        "The order has no authorised payment to capture.");

    public static readonly Error AboveAuthorised = Error.Rule(
        "payment.capture.above_authorised",
        "A capture takes at most the amount that was authorised.");

    public static readonly Error CurrencyMismatch = Error.Rule(
        "payment.capture.currency_mismatch",
        "A capture is in the currency the payment was authorised in.");

    public static readonly Error CollectedOnDelivery = Error.Rule(
        "payment.capture.collected_on_delivery",
        "The payment is collected on delivery, and its channel's report alone records what was taken.");

    public static readonly Error PartialUnsupported = Error.Rule(
        "payment.capture.partial_unsupported",
        "The payment's channel captures only the whole amount it holds.");
}
