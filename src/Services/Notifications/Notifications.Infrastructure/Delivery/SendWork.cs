namespace Notifications.Infrastructure.Delivery;

/// <summary>One leased row: what the pass decides on, and the stamp a resend renders again.</summary>
/// <remarks>
/// No mailbox is projected, since the row holds none (ADR-053 rule 4). The trace pair is the intake's, which the
/// pass restores as its parent (§9.4). <c>LockedUntil</c> is the lease this pass took, which its backoff names.
/// </remarks>
public sealed record SendWork(
    Guid NotificationId,
    Guid EventId,
    Guid CorrelationId,
    Guid OrderId,
    Guid? CustomerId,
    string TemplateKey,
    string Channel,
    string Parameters,
    DateTimeOffset CreatedAt,
    DateTimeOffset? SendStartedAt,
    int? TemplateVersion,
    string? Languages,
    string? TraceParent,
    string? TraceState,
    DateTimeOffset LockedUntil,
    bool FellBack);
