namespace Payments.Application.Reconciliation;

/// <summary>What asking a provider about one payment came to, as the loop counts and paces by it (ADR-252).</summary>
public static class ReconciliationOutcomes
{
    /// <summary>The intent took the verdict its provider holds: a notification that never arrived.</summary>
    public const string Settled = "settled";

    public const string Pending = "pending";

    /// <summary>The intent had no reference, so Start was issued again under its key.</summary>
    public const string Restarted = "restarted";

    /// <summary>A cancelled intent with no reference, whose channel holds nothing under its start key.</summary>
    public const string Unheld = "unheld";

    /// <summary>Money the provider holds for a payment its order's cancellation ended.</summary>
    public const string Late = "late";

    /// <summary>The provider holds no payment under the reference.</summary>
    public const string Unknown = "unknown";

    public const string Mismatch = "mismatch";
    public const string Conflict = "conflict";

    /// <summary>A report with no lifecycle to apply it to yet, as ADR-241's is.</summary>
    public const string Unapplied = "unapplied";

    /// <summary>The intent had moved on between the question and its answer.</summary>
    public const string Stale = "stale";

    /// <summary>The checks ended with nothing found.</summary>
    public const string Closed = "closed";

    /// <summary>The outcomes after which the same question is not worth asking again soon.</summary>
    public static bool IsForAPerson(string outcome) => outcome is Mismatch or Conflict or Unapplied;
}
