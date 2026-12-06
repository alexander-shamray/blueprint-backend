namespace Payments.Infrastructure.Reconciliation;

/// <summary>The pace a provider is asked at about payments it has not reported on (ADR-251).</summary>
public sealed class ReconciliationOptions
{
    public const string SectionName = "Payments:Reconciliation";

    /// <summary>How old a payment is before its first check, so a notification on its way is not raced.</summary>
    public TimeSpan PendingAge { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>How often the loop claims.</summary>
    public TimeSpan Tick { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Payments one pass asks about, which with <see cref="Tick"/> bounds what a provider is asked.</summary>
    public int ClaimBatchSize { get; set; } = 10;

    /// <summary>Longer than a batch's calls, so a slow pass is not claimed again under itself.</summary>
    public int LeaseSeconds { get; set; } = 120;

    /// <summary>The wait after a payment's first check, doubled after each later one.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>The longest wait between two checks of one payment.</summary>
    public TimeSpan MaxInterval { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>How long after it was opened a cancelled payment its provider still holds pending is checked.</summary>
    public TimeSpan CancelledGrace { get; set; } = TimeSpan.FromHours(24);

    /// <summary>What a host refuses to start on, or null.</summary>
    public string? Fault() =>
        PendingAge < TimeSpan.Zero ? $"{SectionName}:PendingAge is negative."
        : Tick <= TimeSpan.Zero ? $"{SectionName}:Tick is not positive."
        : ClaimBatchSize is < 1 or > 100 ? $"{SectionName}:ClaimBatchSize is not between 1 and 100."
        : LeaseSeconds < 1 ? $"{SectionName}:LeaseSeconds is not positive."
        : Interval < TimeSpan.FromSeconds(1) ? $"{SectionName}:Interval is under a second."
        : MaxInterval < Interval ? $"{SectionName}:MaxInterval is shorter than Interval."
        : CancelledGrace < TimeSpan.Zero ? $"{SectionName}:CancelledGrace is negative."
        : null;
}
