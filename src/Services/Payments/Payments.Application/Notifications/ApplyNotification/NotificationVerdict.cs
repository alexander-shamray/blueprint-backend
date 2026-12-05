namespace Payments.Application.Notifications.ApplyNotification;

/// <summary>What the sender is told: the event was taken, or it names a payment not held yet (ADR-241).</summary>
public enum NotificationVerdict
{
    /// <summary>Recorded now or before; a repeat is taken again.</summary>
    Taken,

    /// <summary>No intent holds the reference under this channel, so nothing was recorded.</summary>
    UnknownReference
}
