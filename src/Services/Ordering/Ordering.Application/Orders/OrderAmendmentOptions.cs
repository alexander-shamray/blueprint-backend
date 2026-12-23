namespace Ordering.Application.Orders;

/// <summary>How an amendment the customer has to agree to is put to them.</summary>
public sealed class OrderAmendmentOptions
{
    public const string SectionName = "Ordering:Amendment";

    /// <summary>How long the customer has to answer a proposal, counted from when it was made (ADR-335), and
    /// to pay the supplement of one they accepted, counted from then (ADR-379).</summary>
    public TimeSpan ConsentTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Whether a proposal may come to more than the amount held, its customer paying a supplement; off, one is
    /// refused (ADR-379).</summary>
    public bool SupplementaryPayments { get; set; }
}
