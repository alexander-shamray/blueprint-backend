namespace Common.Contracts.Ordering.V2;

/// <summary>The order's content is final: Shipping creates its shipment on this (ADR-314).</summary>
/// <remarks>No address or free-text personal data (ADR-035, §11.7).</remarks>
public sealed record OrderPacked : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    /// <summary>Whose order it is, or the empty id where they were erased since; absent from an older publisher
    /// (ADR-366).</summary>
    public Guid? CustomerId { get; init; }

    /// <summary>The order's last revision; zero for an order never amended.</summary>
    public required int Revision { get; init; }

    public required decimal TotalAmount { get; init; }

    public required string Currency { get; init; }

    /// <summary>The lines, before any discount and any tax added to them; absent from an older publisher, as the five
    /// below are (ADR-337, ADR-339).</summary>
    public decimal? SubtotalAmount { get; init; }

    /// <summary>What is off the lines and the charges together, a positive amount.</summary>
    public decimal? DiscountAmount { get; init; }

    /// <summary>The charges together, before any discount.</summary>
    public decimal? ChargesAmount { get; init; }

    /// <summary>Every line's and charge's tax: part of what they cost, or added to it to make the total.</summary>
    public decimal? TaxAmount { get; init; }

    public bool? PricesIncludeTax { get; init; }

    /// <summary>What the order costs beside its lines, one of a kind at most.</summary>
    public IReadOnlyList<PackedCharge>? Charges { get; init; }

    public required IReadOnlyList<PackedLine> Lines { get; init; }

    /// <summary>The requests the customer was already erased under when the order was placed (ADR-099).</summary>
    public required IReadOnlyList<Guid> ErasedUnder { get; init; }

    /// <summary>The supplements paid for the order beside its first payment, as <see cref="OrderAmended"/> names each;
    /// empty where it had none, and absent from an older publisher (ADR-411).</summary>
    public IReadOnlyList<int>? SupplementSequences { get; init; }
}

/// <summary>A line as packed: <c>OrderedQuantity</c> is what was asked for, <c>Quantity</c> what goes.</summary>
public sealed record PackedLine(
    Guid LineId,
    Guid ProductId,
    string Unit,
    decimal OrderedQuantity,
    decimal Quantity,
    decimal UnitPrice)
{
    /// <summary>The name the product had when the line was priced (ADR-337).</summary>
    public string? ProductName { get; init; }

    /// <summary>Absent where the deployment taxes nothing, or from an older publisher.</summary>
    public string? TaxCategory { get; init; }

    /// <summary>The category's rate when the line was priced, from zero to one.</summary>
    public decimal? TaxRate { get; init; }

    /// <summary>What is off the line's amount; absent from an older publisher (ADR-339).</summary>
    public decimal? DiscountAmount { get; init; }

    /// <summary>On the line's amount less its discount, part of it where the order's prices include it.</summary>
    public decimal? TaxAmount { get; init; }

    /// <summary>Where the line was filled from; absent on an order confirmed before its lines knew (ADR-358).</summary>
    public Guid? LocationId { get; init; }

    /// <summary>The batches the packer said it was taken from, which may cover less than <c>Quantity</c>; empty where
    /// they said none, and absent from an older publisher (ADR-359).</summary>
    public IReadOnlyList<PackedBatch>? Batches { get; init; }
}

/// <summary>A batch code as it was scanned, and how much of the line came from it.</summary>
public sealed record PackedBatch(string Code, decimal Quantity);

/// <summary>An amount the order costs beside its lines, fixed when it was placed (ADR-339).</summary>
/// <param name="Kind">An open code saying what it is for, such as <c>delivery</c>.</param>
/// <param name="Amount">Before any discount, and before tax where the order's prices exclude it.</param>
/// <param name="TaxCategory">Absent where the deployment taxes nothing.</param>
/// <param name="TaxAmount">On the amount less its discount, part of it where the order's prices include it.</param>
public sealed record PackedCharge(
    string Kind,
    decimal Amount,
    decimal DiscountAmount,
    string? TaxCategory,
    decimal TaxRate,
    decimal TaxAmount);
