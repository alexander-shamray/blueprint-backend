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
}
