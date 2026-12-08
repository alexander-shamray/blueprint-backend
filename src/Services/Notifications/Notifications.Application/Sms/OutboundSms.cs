namespace Notifications.Application.Sms;

/// <summary>One text message as the worker hands it over: rendered, addressed and identified.</summary>
/// <remarks>
/// The notice's id is the message's, so a resend is one the provider has already taken (ADR-270); its text names
/// the notice alone, so no log or fault that prints one holds the number (§13.4).
/// </remarks>
public sealed record OutboundSms(Guid NotificationId, string Number, string Text, DateTimeOffset GiveUpAt)
{
    public override string ToString() => $"{nameof(OutboundSms)} {{ {nameof(NotificationId)} = {NotificationId} }}";
}
