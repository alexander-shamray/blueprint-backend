namespace Payments.Infrastructure.Retention;

/// <summary>How long ADR-241's notification log keeps a row, a deployment's to state (ADR-250).</summary>
public sealed class NotificationLogOptions
{
    public const string SectionName = "Payments:NotificationLog";

    /// <summary>The shortest window a host starts with, since a channel resends and the row tells a repeat.</summary>
    public static readonly TimeSpan MinimumRetention = TimeSpan.FromDays(1);

    /// <summary>The age past which a row is deleted, measured from when it was received.</summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(90);
}
