using Microsoft.Extensions.Options;
using Payments.Infrastructure.Provider;

namespace Payments.Infrastructure.Reconciliation;

/// <summary>Refuses a pace the loop cannot run at, naming its key (§15.4).</summary>
internal sealed class ReconciliationOptionsValidator : IValidateOptions<ReconciliationOptions>
{
    public ValidateOptionsResult Validate(string? name, ReconciliationOptions options) =>
        options.Fault() is { } fault ? ValidateOptionsResult.Fail(fault) : ValidateOptionsResult.Success;
}

/// <summary>The pace a provider is asked at about payments it has not reported on (ADR-252).</summary>
public sealed class ReconciliationOptions
{
    public const string SectionName = "Payments:Reconciliation";

    /// <summary>How old a payment is before its first check, so a notification on its way is not raced.</summary>
    public TimeSpan PendingAge { get; set; } = TimeSpan.FromMinutes(2);

    // A cancelled payment with no reference: its capabilities, the find, Start again, and the void or refund.
    private const int CallsPerCheck = 4;

    /// <summary>How often the loop claims.</summary>
    public TimeSpan Tick { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Payments one pass asks about, which with <see cref="Tick"/> bounds what a provider is asked.</summary>
    public int ClaimBatchSize { get; set; } = 10;

    /// <summary>Longer than a batch's slowest calls, so a slow pass is not claimed again under itself.</summary>
    public int LeaseSeconds { get; set; } = 1200;

    /// <summary>The shortest lease a batch may run under, every row at <see cref="CallsPerCheck"/>.</summary>
    public int MinimumLeaseSeconds =>
        ClaimBatchSize * CallsPerCheck * (int)ProviderHop.TotalRequestTimeout.TotalSeconds;

    /// <summary>The wait after a payment's first check, doubled after each later one.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>The longest wait between two checks of one payment.</summary>
    public TimeSpan MaxInterval { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>How long after it was opened a cancelled payment its provider still holds pending is checked.</summary>
    public TimeSpan CancelledGrace { get; set; } = TimeSpan.FromHours(24);

    /// <summary>How long a refund may stay accepted before it is counted as overdue (ADR-260).</summary>
    public TimeSpan RefundOverdueAge { get; set; } = TimeSpan.FromDays(5);

    /// <summary>How long after its opening a payment due on delivery is overdue for a report (ADR-281).</summary>
    public TimeSpan CollectionOverdueAge { get; set; } = TimeSpan.FromDays(14);

    /// <summary>What a host refuses to start on, or null.</summary>
    public string? Fault() =>
        PendingAge < TimeSpan.Zero ? $"{SectionName}:PendingAge is negative."
        : Tick <= TimeSpan.Zero || Tick > TimeSpan.FromDays(1) ? $"{SectionName}:Tick is not within a day."
        : ClaimBatchSize is < 1 or > 100 ? $"{SectionName}:ClaimBatchSize is not between 1 and 100."
        : LeaseSeconds < MinimumLeaseSeconds
            ? $"{SectionName}:LeaseSeconds is under {MinimumLeaseSeconds}, which a batch's calls can outlast."
        : Interval < TimeSpan.FromSeconds(1) ? $"{SectionName}:Interval is under a second."
        : MaxInterval < Interval ? $"{SectionName}:MaxInterval is shorter than Interval."
        : MaxInterval > TimeSpan.FromDays(30) ? $"{SectionName}:MaxInterval is over thirty days."
        : CancelledGrace < TimeSpan.Zero ? $"{SectionName}:CancelledGrace is negative."
        : RefundOverdueAge <= TimeSpan.Zero || RefundOverdueAge > TimeSpan.FromDays(365)
            ? $"{SectionName}:RefundOverdueAge is not within a year."
        : CollectionOverdueAge <= TimeSpan.Zero || CollectionOverdueAge > TimeSpan.FromDays(365)
            ? $"{SectionName}:CollectionOverdueAge is not within a year."
        : null;
}
