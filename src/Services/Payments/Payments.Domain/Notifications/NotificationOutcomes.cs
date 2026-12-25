namespace Payments.Domain.Notifications;

/// <summary>What Payments did with a reported event, as the log records it (ADR-241).</summary>
public static class NotificationOutcomes
{
    public const int MaxLength = 16;

    /// <summary>The intent moved to the reported verdict.</summary>
    public const string Applied = "applied";

    /// <summary>The intent already held the reported verdict.</summary>
    public const string Repeat = "repeat";

    /// <summary>Nothing to apply: a refund not held here, or a capture of money already kept (ADR-246).</summary>
    public const string Unapplied = "unapplied";

    /// <summary>A payment reported for an intent its order's cancellation had ended.</summary>
    public const string Late = "late";

    /// <summary>The reported amount or currency is not the intent's.</summary>
    public const string Mismatch = "mismatch";

    /// <summary>The reported verdict contradicts the one recorded.</summary>
    public const string Conflict = "conflict";
}
