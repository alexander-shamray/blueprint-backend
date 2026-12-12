namespace Ordering.Application.Orders;

/// <summary>How an amendment the customer has to agree to is put to them.</summary>
public sealed class OrderAmendmentOptions
{
    public const string SectionName = "Ordering:Amendment";

    /// <summary>How long the customer has to answer a proposal, counted from when it was made (ADR-335).</summary>
    public TimeSpan ConsentTimeout { get; set; } = TimeSpan.FromMinutes(5);
}
