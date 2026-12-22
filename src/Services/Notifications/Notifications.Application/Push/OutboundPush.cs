namespace Notifications.Application.Push;

/// <summary>One push as the worker hands it over: rendered, addressed to one device and identified.</summary>
/// <remarks>
/// Its text names the delivery alone, so nothing that prints one holds the token (ADR-117, §13.4); a resend replaces
/// its copy on the device by the collapse key. A notice about no order names none (ADR-364).
/// </remarks>
public sealed record OutboundPush(
    string Platform,
    string AppId,
    string Token,
    string Title,
    string Body,
    Guid? OrderId,
    string TemplateKey,
    string CollapseKey,
    Guid DeliveryId,
    Guid CorrelationId,
    DateTimeOffset GiveUpAt)
{
    public override string ToString() => $"{nameof(OutboundPush)} {{ {nameof(DeliveryId)} = {DeliveryId} }}";
}
