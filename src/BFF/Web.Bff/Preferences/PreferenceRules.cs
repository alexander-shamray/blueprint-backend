// Removed with: Notifications
namespace Web.Bff.Preferences;

/// <summary>ADR-120's vocabulary, as this host checks a write against it before the hop.</summary>
/// <remarks>
/// Notifications' <c>ConsentVocabulary</c> owns each word and checks it again, since the BFF is not all that can reach
/// the method; these are its contract as preferences.proto's comments state it, not a second decision (ADR-120).
/// </remarks>
public static class PreferenceRules
{
    /// <summary>Each topic by its template key: the order events, then the reminders a customer opts in to.</summary>
    public static readonly IReadOnlyList<string> Topics =
    [
        "order-placed",
        "order-confirmed",
        "order-amendment-proposed",
        "order-price-proposed",
        "order-price-lowered",
        "order-packed",
        "order-cancelled",
        "payment-declined",
        "payment-refunded",
        "shipment-dispatched",
        "shipment-delivered",
        "receipt-issued",
        "running-out"
    ];

    public static readonly IReadOnlyList<string> Channels = ["email", "push", "sms"];
}
