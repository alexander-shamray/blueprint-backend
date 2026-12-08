namespace Notifications.Infrastructure.Observability;

/// <summary>What a waiting notice waits on, the <c>step</c> attribute of <c>notifications.waiting</c>.</summary>
public static class WaitingSteps
{
    /// <summary>Ordering's record of the order, or a decline's cancellation on it (ADR-049).</summary>
    public const string OrderRecord = "order_record";

    /// <summary>The owner's answer about the customer, or anything else before the intent (ADR-052).</summary>
    public const string Contact = "contact";

    /// <summary>The relay, once a mail notice's intent is stamped.</summary>
    public const string Relay = "relay";

    /// <summary>The SMS provider, once an SMS notice's intent is stamped (ADR-270).</summary>
    public const string Sms = "sms";

    /// <summary>A push notice's devices or language, before it fans out (the push design's section 4).</summary>
    public const string Devices = "devices";

    /// <summary>A delivery to an FCM device, which waits on Google's provider.</summary>
    public const string Fcm = "fcm";

    /// <summary>A delivery to an APNs device, which waits on Apple's provider.</summary>
    public const string Apns = "apns";

    public static IReadOnlyList<string> All { get; } = [OrderRecord, Contact, Relay, Sms, Devices, Fcm, Apns];
}
