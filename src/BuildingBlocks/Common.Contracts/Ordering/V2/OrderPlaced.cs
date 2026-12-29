namespace Common.Contracts.Ordering.V2;

/// <summary>The fact the fulfilment saga starts on (§9.6), with a decimal quantity (ADR-282).</summary>
public sealed record OrderPlaced : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    public required Guid CustomerId { get; init; }

    public required decimal TotalAmount { get; init; }

    /// <summary>The most the customer was told they may be charged; the total where no line may grow.</summary>
    public required decimal AuthorisationAmount { get; init; }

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
    public IReadOnlyList<PlacedCharge>? Charges { get; init; }

    public required IReadOnlyList<PlacedLine> Lines { get; init; }

    /// <summary>The requests the customer was already erased under when the order was placed (ADR-099).</summary>
    public required IReadOnlyList<Guid> ErasedUnder { get; init; }

    /// <summary>When the prices stop being held; absent, as the limit below is, where they are held to no time.
    /// </summary>
    public DateTimeOffset? PriceHeldUntil { get; init; }

    /// <summary>The latest a hold or a proposal may run to, however often the hold is extended.</summary>
    public DateTimeOffset? PriceLimit { get; init; }

    /// <summary>The payment channel the customer asked for, which Payments judges; absent where they named none, and
    /// from an older publisher.</summary>
    public string? PaymentChannel { get; init; }
}

/// <summary>The price is of one <c>Unit</c>, a UN/CEFACT code, and the quantity counts them (ADR-268).</summary>
public sealed record PlacedLine(Guid LineId, Guid ProductId, string Unit, decimal Quantity, decimal UnitPrice)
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

    /// <summary>Where the line must be filled from; absent where Inventory chooses the location (ADR-358).</summary>
    public Guid? LocationId { get; init; }
}

/// <summary>An amount the order costs beside its lines, fixed when it was placed (ADR-339).</summary>
/// <param name="Kind">An open code saying what it is for, such as <c>delivery</c>.</param>
/// <param name="Amount">Before any discount, and before tax where the order's prices exclude it.</param>
/// <param name="TaxCategory">Absent where the deployment taxes nothing.</param>
/// <param name="TaxAmount">On the amount less its discount, part of it where the order's prices include it.</param>
public sealed record PlacedCharge(
    string Kind,
    decimal Amount,
    decimal DiscountAmount,
    string? TaxCategory,
    decimal TaxRate,
    decimal TaxAmount);
