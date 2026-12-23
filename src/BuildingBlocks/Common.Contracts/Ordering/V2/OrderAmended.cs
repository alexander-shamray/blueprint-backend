namespace Common.Contracts.Ordering.V2;

/// <summary>A confirmed order's lines changed: every line and the new total, at a revision (ADR-319).</summary>
/// <remarks>No customer identity, address or free-text personal data (ADR-035, §11.7).</remarks>
public sealed record OrderAmended : IIntegrationEvent
{
    public required Guid MessageId { get; init; }

    public required Guid CorrelationId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Guid OrderId { get; init; }

    /// <summary>One above the last; a consumer ignores a revision it has already passed (ADR-319).</summary>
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
    public IReadOnlyList<AmendedCharge>? Charges { get; init; }

    /// <summary>The supplement paid for this amendment, as <see cref="OrderAmendmentAccepted.SupplementSequence"/>
    /// numbered it, part of the total from here on; absent where there is none (ADR-372).</summary>
    public int? SupplementSequence { get; init; }

    public required IReadOnlyList<AmendedLine> Lines { get; init; }
}

/// <summary>A line as amended: <c>OrderedQuantity</c> was asked for, <c>Quantity</c> is held now.</summary>
/// <remarks><c>OrderedQuantity</c> is zero on a line an amendment added (ADR-334).</remarks>
public sealed record AmendedLine(
    Guid LineId,
    Guid ProductId,
    string Unit,
    decimal OrderedQuantity,
    decimal Quantity,
    decimal UnitPrice)
{
    /// <summary>The line this one was packed in place of, if any (ADR-334).</summary>
    public Guid? ReplacesLineId { get; init; }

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

    /// <summary>Where the line is filled from; absent on an order confirmed before its lines knew (ADR-358).</summary>
    public Guid? LocationId { get; init; }
}

/// <summary>A charge of an amended order, which no amendment moves (ADR-339).</summary>
/// <param name="Kind">An open code saying what it is for, such as <c>delivery</c>.</param>
/// <param name="Amount">Before any discount, and before tax where the order's prices exclude it.</param>
/// <param name="TaxCategory">Absent where the deployment taxes nothing.</param>
/// <param name="TaxAmount">On the amount less its discount, part of it where the order's prices include it.</param>
public sealed record AmendedCharge(
    string Kind,
    decimal Amount,
    decimal DiscountAmount,
    string? TaxCategory,
    decimal TaxRate,
    decimal TaxAmount);
