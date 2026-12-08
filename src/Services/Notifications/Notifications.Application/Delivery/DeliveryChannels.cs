using Notifications.Application.Preferences;

namespace Notifications.Application.Delivery;

/// <summary>The channels a deployment writes a notice on per event: mail always, the others once configured.</summary>
/// <remarks>
/// With no app named no device row can exist, as registration refuses an app the deployment does not name (ADR-117),
/// and with no provider named no number is read (ADR-269), so either notice would only ever end undelivered.
/// </remarks>
public sealed class DeliveryChannels(bool push, bool sms)
{
    /// <summary>Whether the deployment names an SMS provider, which is also whether a number is read.</summary>
    public bool Sms { get; } = sms;

    /// <summary>Mail first, so a reader of the record finds the mail notice the older rows match.</summary>
    public IReadOnlyList<string> All { get; } =
    [
        ConsentVocabulary.Email,
        .. push ? [ConsentVocabulary.Push] : Array.Empty<string>(),
        .. sms ? [ConsentVocabulary.Sms] : Array.Empty<string>()
    ];
}
