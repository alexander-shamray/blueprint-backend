namespace Notifications.Infrastructure.Delivery;

/// <summary>One leased accepted text: its id, which the provider's read is made under, and when it was owed.</summary>
/// <remarks>The trace pair is the intake's, as <see cref="SendWork"/>'s is; <c>LockedUntil</c> is the lease.</remarks>
public sealed record ReceiptWork(
    Guid NotificationId,
    Guid OrderId,
    DateTimeOffset CreatedAt,
    string? TraceParent,
    string? TraceState,
    DateTimeOffset LockedUntil);
