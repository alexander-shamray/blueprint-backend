namespace Payments.Application.Reconciliation;

/// <summary>How often one payment is asked about, a deployment's to state (ADR-252).</summary>
public readonly record struct ReconciliationPacing(TimeSpan Interval, TimeSpan MaxInterval);

/// <summary>When a payment a check is still owed for is next asked about (ADR-252).</summary>
public static class ReconciliationSchedule
{
    /// <summary>Past this many checks the interval no longer doubles, whatever its ceiling.</summary>
    public const int DoublingCap = 16;

    /// <summary>The wait after a check that was the <paramref name="attempts"/>-th before it.</summary>
    /// <param name="outcome">One a person must look at waits the ceiling at once: asking again says the same.</param>
    public static TimeSpan Delay(int attempts, string outcome, ReconciliationPacing pacing)
    {
        if (ReconciliationOutcomes.IsForAPerson(outcome))
            return pacing.MaxInterval;

        double doubled = pacing.Interval.TotalSeconds * Math.Pow(2, Math.Clamp(attempts, 0, DoublingCap));

        return doubled >= pacing.MaxInterval.TotalSeconds ? pacing.MaxInterval : TimeSpan.FromSeconds(doubled);
    }
}
