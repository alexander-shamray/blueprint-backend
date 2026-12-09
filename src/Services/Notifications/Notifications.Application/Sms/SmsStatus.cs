namespace Notifications.Application.Sms;

/// <summary>What the provider says of a text it took, read under the notice's id (ADR-294).</summary>
public enum SmsStatus
{
    /// <summary>No final word yet: still on its way, a status this version does not know, or none held.</summary>
    Awaited,

    /// <summary>The handset has it.</summary>
    Delivered,

    /// <summary>It will never reach the handset.</summary>
    Failed
}
