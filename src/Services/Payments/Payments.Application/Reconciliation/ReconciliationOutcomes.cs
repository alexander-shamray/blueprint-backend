namespace Payments.Application.Reconciliation;

/// <summary>What asking a provider about one payment came to, as the loop counts and paces by it (ADR-252).</summary>
public static class ReconciliationOutcomes
{
    /// <summary>The intent took the verdict its provider holds: a notification that never arrived.</summary>
    /// <remarks>ADR-258: or an accepted refund took the outcome its provider holds, for the same reason.</remarks>
    public const string Settled = "settled";

    /// <summary>Nothing to apply yet: the payment has no verdict, or an accepted refund no outcome (ADR-258).</summary>
    public const string Pending = "pending";

    /// <summary>The intent had no reference, so Start was issued again under its key.</summary>
    public const string Restarted = "restarted";

    /// <summary>A cancelled intent with no reference, whose channel holds nothing under its start key.</summary>
    public const string Unheld = "unheld";

    /// <summary>Money a provider holds for a payment its order's cancellation ended, found by this check.</summary>
    /// <remarks>ADR-255: what the loop counts is what came of the return that follows it.</remarks>
    public const string Late = "late";

    /// <summary>That money, which an earlier report named and nothing has returned yet.</summary>
    public const string ReturnOwed = "return_owed";

    /// <summary>That money, whose refund failed: read again to see it back, never refunded again (ADR-261).</summary>
    public const string ReturnRefused = "return_refused";

    /// <summary>The money went back: an authorisation was voided or a capture refunded.</summary>
    public const string Returned = "returned";

    /// <summary>The provider took the refund and has not settled it; the next check asks again under its id.</summary>
    public const string Returning = "returning";

    /// <summary>The money did not all go back and no check will move it: for a person, who returns it.</summary>
    /// <remarks>ADR-261: found again by each check until the provider shows the money back.</remarks>
    public const string Unreturned = "unreturned";

    /// <summary>The provider holds no payment under the reference.</summary>
    public const string Unknown = "unknown";

    public const string Mismatch = "mismatch";
    public const string Conflict = "conflict";

    /// <summary>A report nothing here can apply: money taken in one step, reported for a pending intent.</summary>
    public const string Unapplied = "unapplied";

    /// <summary>The intent had moved on between the question and its answer.</summary>
    public const string Stale = "stale";

    /// <summary>The checks ended with nothing found.</summary>
    public const string Closed = "closed";

    /// <summary>The outcomes after which the same question is not worth asking again soon.</summary>
    public static bool IsForAPerson(string outcome) => outcome is Mismatch or Conflict or Unapplied or Unreturned;
}
