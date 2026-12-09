namespace Notifications.Application.Records;

/// <summary>Where a notification stands; all but <c>Pending</c> and <c>Accepted</c> end it (ADR-052).</summary>
/// <remarks>Stored by name, never by number (§7.2), so the member order is no storage contract; ADR-294 adds
/// <c>Accepted</c>, the one wait after a send.</remarks>
public enum NotificationStatus
{
    Pending,

    /// <summary>The relay or provider took it; for a text, its status never arrived (ADR-294).</summary>
    Sent,
    Suppressed,
    Undeliverable,

    /// <summary>A push notice that fanned out: its outcome is its deliveries' (the push design's section 3).</summary>
    Dispatched,

    /// <summary>A text the provider took, whose delivery status is read until it ends (ADR-294).</summary>
    Accepted,

    /// <summary>A text the provider reported on the handset (ADR-294).</summary>
    Delivered,
}
